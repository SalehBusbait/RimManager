using FluentAssertions;
using RimManager.Core.Locators;
using RimManager.Core.Tests.Fakes;
using Xunit;

namespace RimManager.Core.Tests.Locators;

/// <summary>
/// Finding the log the user actually means. RimWorld writes <c>Player.log</c> beside its
/// Config folder and keeps the previous session as <c>Player-prev.log</c> — and after a
/// crash the usual sequence is "the game died, I relaunched it", which overwrites
/// <c>Player.log</c> with a clean run. So the previous file is very often the one holding
/// the crash, and offering only the current one would answer the wrong question in exactly
/// the case this feature exists for.
/// </summary>
public sealed class CrashLogLocatorTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-08-18T14:40:00Z");

    private static InMemoryFileSystem Fs() => new(new FixedClock(Now));

    private const string ConfigDir = "/lowdata/Ludeon Studios/RimWorld by Ludeon Studios/Config";
    private const string LogDir = "/lowdata/Ludeon Studios/RimWorld by Ludeon Studios";

    [Fact]
    public void Both_logs_are_offered_newest_first()
    {
        var fs = Fs();
        fs.AddFile($"{LogDir}/Player.log", "fresh", Now.AddMinutes(-2));
        fs.AddFile($"{LogDir}/Player-prev.log", "the crash", Now.AddMinutes(-30));

        var found = CrashLogLocator.Candidates(fs, ConfigDir);

        found.Select(c => c.Label).Should().Equal("This session", "Previous session");
        found[0].Path.Should().EndWith("Player.log");
        found[1].Path.Should().EndWith("Player-prev.log");
    }

    [Fact]
    public void The_previous_log_alone_is_still_offered()
    {
        var fs = Fs();
        fs.AddFile($"{LogDir}/Player-prev.log", "the crash", Now.AddMinutes(-30));

        CrashLogLocator.Candidates(fs, ConfigDir)
            .Should().ContainSingle().Which.Label.Should().Be("Previous session");
    }

    [Fact]
    public void An_install_that_has_never_run_offers_nothing()
    {
        CrashLogLocator.Candidates(Fs(), ConfigDir).Should().BeEmpty(
            "an empty list is what tells the window to say 'no log yet', not to show an empty table");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void No_config_directory_is_not_a_crash(string? configDir) =>
        CrashLogLocator.Candidates(Fs(), configDir).Should().BeEmpty();

    /// <summary>
    /// The log sits beside Config, not inside it. Getting this backwards would make the
    /// feature find nothing on every real install while passing any test that used the
    /// same wrong path to build its fixture.
    /// </summary>
    [Fact]
    public void The_log_is_looked_for_beside_the_config_folder_not_inside_it()
    {
        var fs = Fs();
        fs.AddFile($"{ConfigDir}/Player.log", "wrong place", Now);

        CrashLogLocator.Candidates(fs, ConfigDir).Should().BeEmpty();
    }

    [Fact]
    public void Each_candidate_carries_when_it_was_written()
    {
        var fs = Fs();
        var written = Now.AddMinutes(-8);
        fs.AddFile($"{LogDir}/Player.log", "fresh", written);

        CrashLogLocator.Candidates(fs, ConfigDir)[0].WrittenUtc.Should().Be(written);
    }
}
