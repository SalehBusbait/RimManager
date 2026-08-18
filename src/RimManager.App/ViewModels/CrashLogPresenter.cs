using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using RimManager.Core.Analysis;
using RimManager.Core.Locators;

namespace RimManager.App.ViewModels;

/// <summary>One suspect, as the window renders it.</summary>
/// <param name="Rank">1-based, so the table reads as a ranking rather than a set.</param>
/// <param name="Hits">How many stack frames named this mod's code.</param>
public sealed record CrashSuspectRow(
    int Rank, string Name, string PackageId, int Hits, string Namespaces);

/// <summary>
/// A log to choose between, with its label already rendered. The formatting lives here
/// rather than on <see cref="CrashLogCandidate"/> because "30 minutes ago" is relative to
/// a clock, and Core does not get to hold one.
/// </summary>
public sealed record CrashLogCandidateRow(string Text, CrashLogCandidate Candidate);

/// <summary>
/// Avalonia-free presentation for the crash-log window: the ranked rows, the sentence
/// above them, the words for each way of having nothing to show, and the text the user
/// copies into a bug thread.
/// <para>
/// Kept out of the view model like every other <c>*Presenter</c> here, because this is
/// where the judgement lives and judgement is what needs testing. The ranking itself is
/// <see cref="CrashLogRanker"/>'s; what this adds is restraint about what the ranking
/// MEANS — a hit count is evidence, not a verdict, and the window must not read as an
/// accusation of whichever mod happens to sit at the top.
/// </para>
/// </summary>
public static class CrashLogPresenter
{
    /// <summary>How many namespaces a row spells out before it starts counting.</summary>
    private const int NamespacesShown = 3;

    public static ImmutableArray<CrashSuspectRow> Rows(CrashReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        return
        [
            .. report.Suspects
                .OrderByDescending(s => s.Hits)
                .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Select((s, i) => new CrashSuspectRow(
                    i + 1, s.DisplayName, s.PackageId.Display, s.Hits, Namespaces(s))),
        ];
    }

    private static string Namespaces(CrashSuspect suspect)
    {
        if (suspect.Namespaces.IsDefaultOrEmpty) return string.Empty;

        var shown = string.Join(", ", suspect.Namespaces.Take(NamespacesShown));
        var rest = suspect.Namespaces.Length - NamespacesShown;
        return rest > 0 ? $"{shown} +{rest}" : shown;
    }

    /// <summary>
    /// The sentence above the table. It reports the SHAPE of the evidence, not a culprit:
    /// one mod far ahead of the rest is a lead worth following, three mods level is a list
    /// to work through, and saying which of those you are looking at is the difference
    /// between a useful tool and one that picks on whichever mod sorts first.
    /// </summary>
    public static string Summarise(CrashReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var rows = Rows(report);
        if (rows.Length == 0) return string.Empty;
        if (rows.Length == 1) return $"“{rows[0].Name}” is the only mod named in this crash.";

        // "Far ahead" as at least twice the runner-up: enough of a gap that the ordering is
        // unlikely to be noise, and simple enough that the user can check it against the
        // column themselves.
        return rows[0].Hits >= rows[1].Hits * 2
            ? $"“{rows[0].Name}” appears the most by a wide margin — start there."
            : $"{rows.Length} mods appear in this crash, none of them far ahead. "
              + "Work down the list.";
    }

    /// <summary>
    /// What to say when there are no rows — which is two completely different situations
    /// and must not share a message. Nothing analysed yet is an instruction; analysed and
    /// found nothing is a RESULT, and a useful one: it means the crash is very likely not
    /// a mod's doing, which is worth saying out loud rather than leaving a blank table to
    /// imply the tool broke.
    /// </summary>
    public static string EmptyMessage(CrashReport report, bool analysed)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (!analysed) return "Choose a log and press Analyze.";

        return report.Suspects.IsDefaultOrEmpty
            ? "This log names no mod code — only RimWorld's own and the libraries every "
              + "install has. Whatever went wrong here, it probably was not a mod."
            : string.Empty;
    }

    /// <summary>The game has never written a log here.</summary>
    public static string NoCandidatesMessage() =>
        "No log found. RimWorld writes one when you run it — start the game once, then come back.";

    /// <summary>"Previous session · 30 minutes ago" — which log, and how stale.</summary>
    public static string Describe(CrashLogCandidate candidate, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return $"{candidate.Label} · {Ago(candidate.WrittenUtc, now)}";
    }

    /// <summary>The candidates as the chooser renders them, in the order given.</summary>
    public static ImmutableArray<CrashLogCandidateRow> Sources(
        IEnumerable<CrashLogCandidate> candidates, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return [.. candidates.Select(c => new CrashLogCandidateRow(Describe(c, now), c))];
    }

    private static string Ago(DateTimeOffset written, DateTimeOffset now)
    {
        var elapsed = now - written;

        if (elapsed < TimeSpan.FromMinutes(1)) return "just now";
        if (elapsed < TimeSpan.FromHours(1))
            return $"{(int)elapsed.TotalMinutes} minutes ago";
        if (elapsed < TimeSpan.FromHours(2)) return "an hour ago";
        if (elapsed < TimeSpan.FromDays(1)) return $"{(int)elapsed.TotalHours} hours ago";

        var days = (int)elapsed.TotalDays;
        return days == 1 ? "yesterday" : $"{days} days ago";
    }

    /// <summary>
    /// The report as text, for pasting where the help actually is. It has to stand alone:
    /// a bare list of mod names in a Discord thread tells the reader nothing about what
    /// produced it, so the source log and its age lead.
    /// </summary>
    public static string CopyText(CrashReport report, CrashLogCandidate? candidate, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(report);

        var text = new StringBuilder();
        text.AppendLine("RimManager · crash log analysis");
        if (candidate is not null) text.AppendLine(Describe(candidate, now));
        text.AppendLine();

        var rows = Rows(report);
        if (rows.Length == 0)
        {
            // Same words as the on-screen message: someone reading the pasted report and
            // someone looking at the window should not have to reconcile two phrasings.
            text.AppendLine("This log names no mod code.");
            return text.ToString();
        }

        foreach (var row in rows)
        {
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{row.Rank}. {row.Name} ({row.PackageId}) — {row.Hits} frames"));
        }

        return text.ToString();
    }
}
