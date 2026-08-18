using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace RimManager.App.Tests;

/// <summary>
/// States the user cannot get out of. Each of these shipped, and each is worse than the
/// feature it guards: a scan overlay nobody lowers covers the whole window and swallows
/// the mouse, an escape hatch that misses one filter leaves the pane as empty as it
/// found it, and an armed launch flag starts the game on somebody else's Apply.
/// <para>
/// Source checks, because <c>MainWindowViewModel</c> is not constructible under test and
/// all three are facts about a call site rather than a value.
/// </para>
/// </summary>
public sealed class StuckStateTests
{
    // --- the scan overlay ----------------------------------------------------

    /// <summary>
    /// <c>ScanStateView</c> covers the entire window and is hit-testable, so
    /// <c>IsScanning</c> is a modal state in everything but name. <c>SwitchModlistAsync</c>
    /// raises it and hands it to <c>ReloadAsync</c> to lower — but the game-missing branch
    /// returns before the try whose finally does the lowering, so switching lists with an
    /// unplugged game drive left the overlay up for the rest of the session, over the very
    /// buttons ("Locate…", "Auto-detect") that would have fixed it.
    /// </summary>
    [Fact]
    public void Reload_lowers_the_scan_overlay_on_the_game_missing_path()
    {
        var reload = RepoPaths.HubMember("private async Task ReloadAsync()");

        var gameMissing = Regex.Match(
            reload, @"if \(IsGameMissing\)\s*\{(?<body>(?:[^{}]|\{[^{}]*\})*)\}",
            RegexOptions.Singleline);

        gameMissing.Success.Should().BeTrue("the early return this guards must still exist");
        gameMissing.Groups["body"].Value.Should().Contain("IsScanning = false",
            "a caller raised the overlay and is relying on this method to lower it — "
            + "an early return that lowers IsBusy alone leaves the window covered for good");
    }

    // --- the filter escape hatch --------------------------------------------

    /// <summary>
    /// Everything <c>IsFiltering</c> counts as narrowing the lists. The empty state's
    /// "Clear filters" button promises to lift all of it; when the two lists disagree the
    /// button is a dead control on the one screen where the user has nothing else to try.
    /// </summary>
    private static readonly string[] FilterTerms =
    [
        "SearchText", "SourceFilter", "WarningsOnly", "AllTags", "UntaggedOnly", "FavouritesOnly",
    ];

    /// <summary>Identifiers in the expression that are syntax or LINQ, not filter state.</summary>
    private static readonly HashSet<string> NotFilterState =
        ["IsNullOrWhiteSpace", "Any", "IsSelected"];

    [Fact]
    public void Clear_filters_resets_every_filter_that_narrows_the_lists()
    {
        var clear = RepoPaths.HubMember("private void ClearFilters()");

        foreach (var term in FilterTerms)
        {
            clear.Should().Contain(term,
                $"IsFiltering counts {term}, so a pane narrowed by it stays narrowed after "
                + "the escape hatch runs");
        }
    }

    /// <summary>
    /// Keeps the list above honest. Without this, adding a seventh filter to IsFiltering
    /// satisfies the guard above by never being mentioned in it — which is exactly how
    /// FavouritesOnly came to be missed when it was added after ClearFilters was written.
    /// </summary>
    [Fact]
    public void The_guards_list_of_filters_is_the_one_IsFiltering_uses()
    {
        var member = RepoPaths.HubMember("public bool IsFiltering =>");
        var expression = member[(member.IndexOf("=>", StringComparison.Ordinal) + 2)..];

        var mentioned = Regex.Matches(expression, @"\b[A-Z][A-Za-z]+\b")
            .Select(m => m.Value)
            .Where(name => !NotFilterState.Contains(name))
            .ToHashSet();

        mentioned.Should().BeEquivalentTo(FilterTerms,
            "if IsFiltering gained or lost a term, this guard's list — and ClearFilters — "
            + "have to learn about it in the same edit");
    }

    // --- the launch-after-apply flag ----------------------------------------

    /// <summary>
    /// ⌘↵ arms a flag and lets the write carry it out, so the arming code has to know
    /// whether a write is coming. It asked the commit BAR instead, which answers a
    /// different question and got both interesting cases backwards: a routine apply
    /// (no bar) cleared the flag before the write finished, so ⌘↵ never launched; and a
    /// refusal (blocked bar) left it armed, so a later ordinary Apply started the game.
    /// </summary>
    [Fact]
    public void Apply_and_launch_decides_from_the_apply_outcome_not_the_commit_bar()
    {
        var applyAndLaunch = RepoPaths.HubMember("private void ApplyAndLaunch()");

        applyAndLaunch.Should().NotContain("Commit.IsVisible",
            "the bar's visibility is not evidence that a write is or is not coming — "
            + "RequestApply's own outcome is");
    }
}
