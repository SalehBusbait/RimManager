using System.Collections.Immutable;
using RimManager.Core.Abstractions;

namespace RimManager.Core.Locators;

/// <summary>One log file the user could analyse, with enough to choose between them.</summary>
/// <param name="Label">"This session" / "Previous session" — what the file means, not what it is called.</param>
/// <param name="Path">Absolute path.</param>
/// <param name="WrittenUtc">Last write time, so the window can say how long ago.</param>
public sealed record CrashLogCandidate(string Label, string Path, DateTimeOffset WrittenUtc);

/// <summary>
/// Finds RimWorld's own log files. The game writes <c>Player.log</c> into its data folder —
/// the parent of the <c>Config</c> directory this app already resolves — and rotates the
/// last session to <c>Player-prev.log</c>.
/// <para>
/// Both are offered, newest first, and the previous one is not a nicety: after a crash the
/// natural next act is to relaunch the game, which overwrites <c>Player.log</c> with a
/// clean run. Offering only the current file would answer the wrong question in precisely
/// the situation the analysis exists for.
/// </para>
/// </summary>
public static class CrashLogLocator
{
    private const string CurrentName = "Player.log";
    private const string PreviousName = "Player-prev.log";

    /// <summary>
    /// The logs present for this install, newest first. Empty when the game has never run,
    /// when no config directory is known, or when the folder cannot be read — all of which
    /// are ordinary states the caller reports as words rather than as an empty table.
    /// </summary>
    public static ImmutableArray<CrashLogCandidate> Candidates(IFileSystem fs, string? configDir)
    {
        ArgumentNullException.ThrowIfNull(fs);
        if (string.IsNullOrWhiteSpace(configDir)) return [];

        // Beside Config, never inside it. Getting this backwards finds nothing on every
        // real install while passing any test whose fixture repeats the same mistake.
        var logDir = Path.GetDirectoryName(configDir.TrimEnd('/', '\\'));
        if (string.IsNullOrEmpty(logDir)) return [];

        var found = ImmutableArray.CreateBuilder<CrashLogCandidate>(2);
        Add(found, fs, logDir, CurrentName, "This session");
        Add(found, fs, logDir, PreviousName, "Previous session");

        return [.. found.OrderByDescending(c => c.WrittenUtc)];
    }

    private static void Add(
        ImmutableArray<CrashLogCandidate>.Builder found,
        IFileSystem fs, string logDir, string name, string label)
    {
        var path = Path.Combine(logDir, name);

        // Stat rather than FileExists: the write time is half of what makes the two
        // candidates distinguishable on screen, and it costs the same call.
        if (fs.Stat(path) is { IsDirectory: false } entry)
        {
            found.Add(new CrashLogCandidate(label, path, entry.LastWriteUtc));
        }
    }
}
