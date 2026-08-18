using System;
using System.Collections.Immutable;
using System.Linq;
using FluentAssertions;
using RimManager.App.ViewModels;
using RimManager.Core.Analysis;
using RimManager.Core.Domain;
using RimManager.Core.Locators;
using Xunit;

namespace RimManager.App.Tests;

/// <summary>
/// The words and the ordering around a crash report. The ranking itself is
/// <c>CrashLogRankerTests</c>' job; this is everything the window says on top of it —
/// including the three answers that are not a table, which is where a diagnostic tool
/// either helps or wastes the user's evening.
/// </summary>
public sealed class CrashLogPresenterTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-08-18T14:40:00Z");

    private static CrashSuspect Suspect(string id, string name, int hits, params string[] namespaces) =>
        new(ModId.From(id), name, hits, [.. namespaces]);

    // --- rows ----------------------------------------------------------------

    [Fact]
    public void Suspects_are_listed_most_implicated_first_and_ranked_from_one()
    {
        var report = new CrashReport(
        [
            Suspect("b.mod", "Bee", 3, "Bee"),
            Suspect("a.mod", "Ay", 11, "Ay", "Ay.Patches"),
        ]);

        var rows = CrashLogPresenter.Rows(report);

        rows.Select(r => r.Name).Should().Equal("Ay", "Bee");
        rows.Select(r => r.Rank).Should().Equal(1, 2);
        rows[0].Hits.Should().Be(11);
    }

    /// <summary>
    /// A hit count is evidence, not a verdict, and the gap between first and second is the
    /// part a user can act on. One mod far ahead is a lead; three mods level is a list to
    /// work through, and saying so stops the top row being read as an accusation.
    /// </summary>
    [Fact]
    public void A_clear_leader_is_called_out_and_a_close_field_is_not()
    {
        var runaway = CrashLogPresenter.Summarise(new CrashReport(
            [Suspect("a", "Ay", 20, "Ay"), Suspect("b", "Bee", 2, "Bee")]));

        var level = CrashLogPresenter.Summarise(new CrashReport(
            [Suspect("a", "Ay", 5, "Ay"), Suspect("b", "Bee", 4, "Bee"), Suspect("c", "Cee", 4, "Cee")]));

        runaway.Should().Contain("Ay").And.Contain("most");
        level.Should().Contain("3", "a level field is a list to work through, not a culprit");
        level.Should().NotContain("most", "nothing here stands out, and claiming it does is a guess");
    }

    [Fact]
    public void A_rows_namespaces_are_shown_but_kept_to_a_readable_few()
    {
        var row = CrashLogPresenter.Rows(new CrashReport(
            [Suspect("a", "Ay", 9, "Ay", "Ay.Patches", "Ay.Defs", "Ay.Harmony", "Ay.UI")]))[0];

        row.Namespaces.Should().StartWith("Ay");
        row.Namespaces.Should().Contain("+2", "the tail is counted rather than wrapped over three lines");
    }

    // --- the three answers that are not a table ------------------------------

    [Fact]
    public void A_log_naming_only_vanilla_code_says_so_rather_than_showing_nothing()
    {
        CrashLogPresenter.EmptyMessage(CrashReport.Empty, analysed: true)
            .Should().Contain("no mod")
            .And.NotContain("error", "finding nothing is a result, not a failure");
    }

    [Fact]
    public void Before_anything_is_analysed_the_window_says_what_to_do()
    {
        CrashLogPresenter.EmptyMessage(CrashReport.Empty, analysed: false)
            .Should().Contain("Analyze");
    }

    [Fact]
    public void With_no_log_at_all_the_reason_names_the_game_not_the_app()
    {
        CrashLogPresenter.NoCandidatesMessage()
            .Should().Contain("RimWorld").And.Contain("run");
    }

    // --- choosing between the two logs ---------------------------------------

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(45, "45 minutes ago")]
    [InlineData(60, "an hour ago")]
    [InlineData(200, "3 hours ago")]
    [InlineData(3000, "2 days ago")]
    public void A_candidate_says_how_long_ago_it_was_written(int minutesAgo, string expected)
    {
        var candidate = new CrashLogCandidate("This session", "/x/Player.log", Now.AddMinutes(-minutesAgo));

        CrashLogPresenter.Describe(candidate, Now).Should().Contain(expected);
    }

    [Fact]
    public void A_candidates_description_leads_with_which_session_it_is()
    {
        var candidate = new CrashLogCandidate("Previous session", "/x/Player-prev.log", Now.AddMinutes(-90));

        CrashLogPresenter.Describe(candidate, Now).Should().StartWith("Previous session");
    }

    // --- the report the user pastes into a bug thread ------------------------

    /// <summary>
    /// Copy report is how this leaves the app, so it has to stand alone: which log, when,
    /// and the ranked names. A bare list of mod names in a Discord thread is unreadable
    /// without knowing what produced it.
    /// </summary>
    [Fact]
    public void The_copied_report_names_its_source_and_every_suspect()
    {
        var report = new CrashReport([Suspect("a", "Ay", 11, "Ay"), Suspect("b", "Bee", 3, "Bee")]);
        var candidate = new CrashLogCandidate("Previous session", "/x/Player-prev.log", Now.AddMinutes(-30));

        var text = CrashLogPresenter.CopyText(report, candidate, Now);

        text.Should().Contain("Previous session").And.Contain("Ay").And.Contain("Bee");
        text.Should().Contain("11", "the hit counts are the evidence, so they travel with the names");
    }

    [Fact]
    public void The_copied_report_of_an_empty_analysis_still_says_what_was_looked_at()
    {
        var candidate = new CrashLogCandidate("This session", "/x/Player.log", Now);

        CrashLogPresenter.CopyText(CrashReport.Empty, candidate, Now)
            .Should().Contain("This session").And.Contain("no mod");
    }
}
