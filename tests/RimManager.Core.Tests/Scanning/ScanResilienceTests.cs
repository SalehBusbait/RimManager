using FluentAssertions;
using RimManager.Core.Abstractions;
using RimManager.Core.Domain;
using RimManager.Core.Parsing;
using RimManager.Core.Scanning;
using RimManager.Core.Tests.Fakes;
using Xunit;

namespace RimManager.Core.Tests.Scanning;

/// <summary>
/// One unreadable folder must cost one mod, not the library. The scanner guarded only
/// the About.xml read, and only against <see cref="IOException"/> — but a permission-denied
/// file or directory throws <see cref="UnauthorizedAccessException"/>, which is not an
/// IOException, so it escaped <c>Scan</c> entirely. The app's outer catch then reported
/// "Could not read the mod folders … Check Settings ▸ Paths" over an empty window, on an
/// install where 583 of 584 mods were perfectly readable — and pointed the user at paths
/// that were not the problem. The hub's own catch comment quotes the real message this
/// produced: "Access to the path '…294100' is denied".
/// </summary>
public sealed class ScanResilienceTests
{
    /// <summary>An <see cref="IFileSystem"/> that refuses one path, the way an ACL does.</summary>
    private sealed class DeniesOnePath(IFileSystem inner, string denied, Exception failure) : IFileSystem
    {
        private void Gate(string path)
        {
            if (path.Replace('\\', '/').Contains(denied, StringComparison.OrdinalIgnoreCase)) throw failure;
        }

        public bool FileExists(string path) { Gate(path); return inner.FileExists(path); }
        public bool DirectoryExists(string path) { Gate(path); return inner.DirectoryExists(path); }
        public string ReadAllText(string path) { Gate(path); return inner.ReadAllText(path); }
        public Stream OpenRead(string path) { Gate(path); return inner.OpenRead(path); }
        public FileEntry? Stat(string path) { Gate(path); return inner.Stat(path); }

        public Task<string> ReadAllTextAsync(string path, CancellationToken ct = default)
        {
            Gate(path);
            return inner.ReadAllTextAsync(path, ct);
        }

        public IEnumerable<FileEntry> EnumerateEntries(string directory)
        {
            Gate(directory);
            return inner.EnumerateEntries(directory);
        }

        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void DeleteFile(string path) => inner.DeleteFile(path);
        public void DeleteDirectory(string path, bool recursive) => inner.DeleteDirectory(path, recursive);
        public Task<string?> AtomicWriteAsync(
            string path, ReadOnlyMemory<byte> bytes, bool backup = true, CancellationToken ct = default) =>
            inner.AtomicWriteAsync(path, bytes, backup, ct);
    }

    private static InMemoryFileSystem WithTwoMods()
    {
        var fs = new InMemoryFileSystem(new FixedClock(DateTimeOffset.Parse("2026-08-18T00:00:00Z")));
        fs.AddFile("/mods/good/About/About.xml",
            "<ModMetaData><packageId>a.good</packageId><name>Good</name></ModMetaData>");
        fs.AddFile("/mods/locked/About/About.xml",
            "<ModMetaData><packageId>b.locked</packageId><name>Locked</name></ModMetaData>");
        return fs;
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("io")]
    public void An_unreadable_mod_folder_costs_one_mod_and_a_warning_not_the_scan(string kind)
    {
        Exception failure = kind == "denied"
            ? new UnauthorizedAccessException("Access to the path '/mods/locked' is denied.")
            : new IOException("The device is not ready.");

        var fs = new DeniesOnePath(WithTwoMods(), "/mods/locked", failure);
        var roots = new[] { new ModSourceRoot("/mods", ModSource.Local) };

        var result = new ModScanner(fs, NullModCache.Instance).Scan(roots, "1.6");

        result.Mods.Select(m => m.PackageId.Value).Should().Contain("a.good",
            "the readable mod is still a mod");
        result.Warnings.Should().Contain(w => w.Message.Contains("locked"),
            "the folder that failed has to be named, or the user cannot act on it");
    }

    /// <summary>
    /// The same rule one level up: a root the process cannot enumerate (a Workshop folder
    /// on a disconnected drive, a OneDrive placeholder tree) must not take the roots that
    /// are readable down with it.
    /// </summary>
    [Fact]
    public void An_unreadable_root_does_not_stop_the_other_roots()
    {
        var fs = new DeniesOnePath(
            WithTwoMods(), "/workshop", new UnauthorizedAccessException("denied"));
        var roots = new[]
        {
            new ModSourceRoot("/workshop", ModSource.Workshop),
            new ModSourceRoot("/mods", ModSource.Local),
        };

        var result = new ModScanner(fs, NullModCache.Instance).Scan(roots, "1.6");

        result.Mods.Should().HaveCount(2, "both local mods are readable");
    }
}

/// <summary>
/// A corrupt <c>ModsConfig.xml</c> must degrade to "no config", not to a failed load.
/// The file is rewritten by RimWorld on every exit and is the one file another tool is
/// most likely to mangle; the user's modlists — the actual source of truth — are
/// untouched by that, so a window showing every installed mod with the game's order
/// unknown is the honest result. <c>Parse</c> stays strict for the call site that wants
/// the exception.
/// </summary>
public sealed class ModsConfigParserToleranceTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<ModsConfigData><activeMods><li>a.mod</li>")]   // truncated mid-write
    [InlineData("not xml at all")]
    [InlineData("<?xml version=\"1.0\"?>")]                       // declaration, no root
    [InlineData("\0\0\0\0")]                                      // zero-filled by a bad shutdown
    public void Junk_yields_no_config_rather_than_an_exception(string xml)
    {
        ModsConfigParser.TryParse(xml, out var config).Should().BeFalse();
        config.Should().BeNull(
            "an empty ModsConfig would claim the game has NO active mods, which reads as a "
            + "560-mod drift — null says 'unknown', which is what we actually know");
    }

    [Fact]
    public void A_readable_config_still_parses()
    {
        const string xml = """
            <ModsConfigData>
              <version>1.6.4871 rev590</version>
              <activeMods><li>ludeon.rimworld</li><li>a.mod</li></activeMods>
            </ModsConfigData>
            """;

        ModsConfigParser.TryParse(xml, out var config).Should().BeTrue();
        config!.ActiveMods.Select(m => m.Value).Should().Equal("ludeon.rimworld", "a.mod");
    }
}
