using FluentAssertions;
using RimManager.Core.Domain;
using RimManager.Core.Scanning;
using RimManager.Core.Tests.Fakes;
using Xunit;

namespace RimManager.Core.Tests.Scanning;

public sealed class ContentDetectorTests
{
    private static InMemoryFileSystem Fs() =>
        new(new FixedClock(DateTimeOffset.Parse("2026-07-24T00:00:00Z")));

    [Fact]
    public void Detects_content_at_root()
    {
        var fs = Fs();
        fs.AddFile("/mods/x/Defs/things.xml", "<Defs/>");
        fs.AddFile("/mods/x/Textures/a.png", "img");

        var flags = ContentDetector.Detect(fs, "/mods/x");

        flags.Should().HaveFlag(ContentFlags.Defs);
        flags.Should().HaveFlag(ContentFlags.Textures);
        flags.Should().NotHaveFlag(ContentFlags.Assemblies);
    }

    [Fact]
    public void Detects_assemblies_only_when_a_dll_is_present()
    {
        var fs = Fs();
        fs.AddFile("/mods/x/Assemblies/readme.txt", "not a dll");
        ContentDetector.Detect(fs, "/mods/x").Should().NotHaveFlag(ContentFlags.Assemblies);

        fs.AddFile("/mods/x/Assemblies/Mod.dll", "MZ");
        ContentDetector.Detect(fs, "/mods/x").Should().HaveFlag(ContentFlags.Assemblies);
    }

    [Fact]
    public void Unions_the_active_version_subfolder()
    {
        var fs = Fs();
        fs.AddFile("/mods/x/About/About.xml", "<ModMetaData/>");
        fs.AddFile("/mods/x/1.5/Assemblies/Old.dll", "MZ");
        fs.AddFile("/mods/x/1.6/Assemblies/Mod.dll", "MZ");
        fs.AddFile("/mods/x/1.5/Sounds/old.wav", "riff");

        ContentDetector.Detect(fs, "/mods/x", "1.6").Should().HaveFlag(ContentFlags.Assemblies);

        // With a folder for the running version present, the others are not read: the
        // game adds exactly one version folder, never a union of them.
        ContentDetector.Detect(fs, "/mods/x", "1.6")
            .Should().NotHaveFlag(ContentFlags.Sounds, "1.5 is not loaded when 1.6 exists");
    }

    /// <summary>
    /// The single most common state of the Workshop after a RimWorld release: a mod
    /// whose newest folder is older than the running game. RimWorld does NOT ignore it —
    /// <c>ModContentPack.InitLoadFolders</c> parses every version-named subfolder and
    /// picks the highest one at or below the running version. Verified by decompiling
    /// the game's own <c>Assembly-CSharp.dll</c>, not from documentation.
    /// </summary>
    [Fact]
    public void A_mod_with_no_folder_for_this_version_falls_back_to_the_highest_older_one()
    {
        var fs = Fs();
        fs.AddFile("/mods/x/About/About.xml", "<ModMetaData/>");
        fs.AddFile("/mods/x/1.4/Sounds/old.wav", "riff");
        fs.AddFile("/mods/x/1.5/Assemblies/Mod.dll", "MZ");

        var flags = ContentDetector.Detect(fs, "/mods/x", "1.6");

        flags.Should().HaveFlag(ContentFlags.Assemblies,
            "1.5 is the highest folder at or below 1.6, so the game loads it — and its "
            + "assemblies are exactly what conflict detection must not miss");
        flags.Should().NotHaveFlag(ContentFlags.Sounds, "only ONE version folder is chosen");
    }

    /// <summary>
    /// The mirror case, and the one the old test had backwards: when every version
    /// folder is NEWER than the running game, the game still loads one — the lowest —
    /// rather than nothing. That is the <c>best.Major == 0</c> clause in
    /// <c>InitLoadFolders</c>: the first candidate is always taken, and only a candidate
    /// at or below the running version may replace it.
    /// </summary>
    [Fact]
    public void When_every_version_folder_is_newer_the_lowest_one_is_still_loaded()
    {
        var fs = Fs();
        fs.AddFile("/mods/x/About/About.xml", "<ModMetaData/>");
        fs.AddFile("/mods/x/1.7/Assemblies/Mod.dll", "MZ");
        fs.AddFile("/mods/x/1.8/Sounds/new.wav", "riff");

        var flags = ContentDetector.Detect(fs, "/mods/x", "1.6");

        flags.Should().HaveFlag(ContentFlags.Assemblies, "1.7 is the lowest of the newer folders");
        flags.Should().NotHaveFlag(ContentFlags.Sounds, "1.8 is not the one chosen");
    }

    /// <summary>
    /// <c>Common</c> is not a convention mod authors invented — the game appends it to
    /// every mod's load folders whenever the directory exists, alongside whichever
    /// version folder was chosen and the root
    /// (<c>ModContentPack.CommonFolderName = "Common"</c>). Nothing in RimManager looked
    /// at it, so a mod keeping its assemblies there read as having none.
    /// </summary>
    [Fact]
    public void The_Common_folder_loads_alongside_the_version_folder_and_the_root()
    {
        var fs = Fs();
        fs.AddFile("/mods/x/About/About.xml", "<ModMetaData/>");
        fs.AddFile("/mods/x/Common/Assemblies/Shared.dll", "MZ");
        fs.AddFile("/mods/x/1.6/Defs/things.xml", "<Defs/>");
        fs.AddFile("/mods/x/Textures/root.png", "img");

        var flags = ContentDetector.Detect(fs, "/mods/x", "1.6");

        flags.Should().HaveFlag(ContentFlags.Assemblies, "Common always loads when present");
        flags.Should().HaveFlag(ContentFlags.Defs);
        flags.Should().HaveFlag(ContentFlags.Textures, "the root always loads too");
    }

    /// <summary>
    /// The same fallback, one level up: when <c>LoadFolders.xml</c> defines no entry for
    /// the running version, the game does not union every entry it finds — it picks the
    /// highest DEFINED version at or below the running one.
    /// </summary>
    [Fact]
    public void LoadFolders_falls_back_to_the_highest_defined_version_not_to_all_of_them()
    {
        var fs = Fs();
        fs.AddFile("/mods/x/LoadFolders.xml", """
            <loadFolders>
              <v1.4><li>Legacy</li></v1.4>
              <v1.5><li>Current</li></v1.5>
            </loadFolders>
            """);
        fs.AddFile("/mods/x/Legacy/Sounds/old.wav", "riff");
        fs.AddFile("/mods/x/Current/Assemblies/Mod.dll", "MZ");

        var flags = ContentDetector.Detect(fs, "/mods/x", "1.6");

        flags.Should().HaveFlag(ContentFlags.Assemblies, "v1.5 is the highest entry at or below 1.6");
        flags.Should().NotHaveFlag(ContentFlags.Sounds,
            "unioning every version's folders reports content the game will never load");
    }

    /// <summary>The last resort the game reaches for: the <c>default</c> entry.</summary>
    [Fact]
    public void LoadFolders_uses_the_default_entry_when_no_version_entry_applies()
    {
        var fs = Fs();
        fs.AddFile("/mods/x/LoadFolders.xml", """
            <loadFolders>
              <default><li>Anywhere</li></default>
              <v1.9><li>Future</li></v1.9>
            </loadFolders>
            """);
        fs.AddFile("/mods/x/Anywhere/Assemblies/Mod.dll", "MZ");
        fs.AddFile("/mods/x/Future/Sounds/new.wav", "riff");

        var flags = ContentDetector.Detect(fs, "/mods/x", "1.6");

        flags.Should().HaveFlag(ContentFlags.Assemblies);
        flags.Should().NotHaveFlag(ContentFlags.Sounds, "1.9 is above the running version");
    }

    [Fact]
    public void LoadFolders_redirects_detection_to_named_folders()
    {
        // Harmony-style: 1.6 loads root + "Current", where the dll actually lives.
        var fs = Fs();
        fs.AddFile("/mods/harmony/LoadFolders.xml", """
            <loadFolders>
              <v1.4><li>/</li><li>1.4</li></v1.4>
              <v1.6><li>/</li><li>Current</li></v1.6>
            </loadFolders>
            """);
        fs.AddFile("/mods/harmony/Current/Assemblies/0Harmony.dll", "MZ");
        fs.AddFile("/mods/harmony/1.4/Assemblies/0Harmony.dll", "MZ");

        ContentDetector.Detect(fs, "/mods/harmony", "1.6").Should().HaveFlag(ContentFlags.Assemblies);
    }

    [Fact]
    public void LoadFolders_is_authoritative_and_can_exclude_root()
    {
        // v1.6 lists ONLY "Current" (not "/"), so root Defs must be ignored.
        var fs = Fs();
        fs.AddFile("/mods/x/LoadFolders.xml", "<loadFolders><v1.6><li>Current</li></v1.6></loadFolders>");
        fs.AddFile("/mods/x/Defs/root.xml", "<Defs/>");
        fs.AddFile("/mods/x/Current/Assemblies/Mod.dll", "MZ");

        var flags = ContentDetector.Detect(fs, "/mods/x", "1.6");

        flags.Should().HaveFlag(ContentFlags.Assemblies);
        flags.Should().NotHaveFlag(ContentFlags.Defs, "root is not listed for v1.6");
    }

    /// <summary>NF-10 · the Workshop-item-as-mod-list shape: the payload sits at the
    /// root, and only the root — version subfolders never carry one.</summary>
    [Fact]
    public void A_rwlist_at_the_root_is_a_fact_and_one_in_a_subfolder_is_not()
    {
        var fs = Fs();
        fs.AddFile("/mods/list/About/About.xml", "<ModMetaData/>");
        fs.AddFile("/mods/list/My Colony List.rwlist", "{}");

        ContentDetector.Detect(fs, "/mods/list").Should().HaveFlag(ContentFlags.RwList);

        var nested = Fs();
        nested.AddFile("/mods/x/About/About.xml", "<ModMetaData/>");
        nested.AddFile("/mods/x/1.6/bundle.rwlist", "{}");

        ContentDetector.Detect(nested, "/mods/x", "1.6")
            .Should().NotHaveFlag(ContentFlags.RwList, "the defined shape is root-only");
    }
}
