using FluentAssertions;
using RimManager.Integrations.Steamworks;
using Xunit;

namespace RimManager.Integration.Tests;

/// <summary>
/// The path this picks is handed to <c>NativeLibrary.Load</c>, which runs the library's
/// <c>DllMain</c> in this process. It used to be picked by
/// <c>EnumerateFiles(gameDir, name, AllDirectories).FirstOrDefault()</c> — and the game
/// directory contains <c>Mods/</c>, third-party content this application installs there
/// itself. NTFS returns entries alphabetically, where "Mods" sorts before
/// "RimWorldWin64_Data", so a mod shipping a file named <c>steam_api64.dll</c> was the one
/// that got executed.
/// </summary>
public sealed class SteamApiLibraryTests : IDisposable
{
    private readonly string _game = Path.Combine(
        Path.GetTempPath(), "rimmanager-steamapi-" + Guid.NewGuid().ToString("N")[..8]);

    public SteamApiLibraryTests() => Directory.CreateDirectory(_game);

    public void Dispose()
    {
        try { Directory.Delete(_game, recursive: true); } catch (IOException) { }
    }

    /// <summary>Writes a file with the platform's library name into a folder under the
    /// game directory, and answers where it landed.</summary>
    private string Plant(string relativeDirectory, string content)
    {
        var directory = Path.Combine(_game, relativeDirectory);
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, SteamApiLibrary.FileName);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>The headline: the decoy is there, it sorts first, and it must still lose.</summary>
    [Fact]
    public void A_mod_shipping_the_library_is_never_what_gets_loaded()
    {
        var decoy = Plant(Path.Combine("Mods", "aaa-malicious"), "a mod's file");
        var shipped = Plant(SteamApiLibrary.PluginDirectories[0], "the game's own");

        var found = SteamApiLibrary.Find(_game);

        found.Should().Be(shipped);
        found.Should().NotBe(decoy, "a mod's file is never executed as native code");
    }

    /// <summary>
    /// And with no shipped copy to prefer, the answer is still not the mod's — "this
    /// install has no Steamworks library" is a message we have; loading a mod's binary is
    /// not a fallback.
    /// </summary>
    [Fact]
    public void With_only_a_mods_copy_present_the_answer_is_no_library_at_all()
    {
        Plant(Path.Combine("Mods", "aaa-malicious"), "a mod's file");

        SteamApiLibrary.Find(_game).Should().BeNull();
    }

    /// <summary>The invariant behind all of it, stated once.</summary>
    [Fact]
    public void No_candidate_path_descends_through_the_mods_folder()
    {
        var mods = Path.Combine(_game, "Mods") + Path.DirectorySeparatorChar;

        SteamApiLibrary.Candidates(_game).Should().OnlyContain(
            candidate => !candidate.StartsWith(mods, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Measured, not assumed: the live 1.6.4871 install ships it exactly here.</summary>
    [SkippableFact]
    public void The_first_place_looked_is_where_the_live_install_keeps_it()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "the plugin folder is named per platform");

        SteamApiLibrary.Candidates(_game).First().Should().Be(
            Path.Combine(_game, "RimWorldWin64_Data", "Plugins", "x86_64", "steam_api64.dll"));
    }

    /// <summary>
    /// The sibling defect. An <c>AllDirectories</c> walk throws
    /// <c>UnauthorizedAccessException</c> when recursion reaches a folder this user may not
    /// read, and that does <b>not</b> derive from <c>IOException</c> — the only type the
    /// catch named. The child died unhandled and the parent reported "helper failed
    /// (exit N)" instead of the message written for "this install has no Steamworks library".
    /// </summary>
    [Fact]
    public void A_folder_the_walk_may_not_read_answers_null_rather_than_throwing()
    {
        string? found = null;
        Action act = () => found = SteamApiLibrary.Find(
            _game, _ => throw new UnauthorizedAccessException("Access to the path is denied."));

        act.Should().NotThrow("an unreadable folder is 'no library here', not a crash");
        found.Should().BeNull();
    }

    /// <summary>The IOException arm, against a real filesystem rather than the seam.</summary>
    [Fact]
    public void A_game_directory_that_is_not_a_directory_answers_null()
    {
        var file = Path.Combine(_game, "not-a-folder.txt");
        File.WriteAllText(file, "x");

        SteamApiLibrary.Find(file).Should().BeNull();
    }

    [Fact]
    public void An_unset_game_directory_answers_null_without_probing_anything()
    {
        SteamApiLibrary.Find("   ").Should().BeNull();
    }
}
