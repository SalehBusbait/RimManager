using System;
using System.IO;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace RimManager.App.Tests;

/// <summary>
/// Each pane counts its OWN selection.
/// <para>
/// One shared <c>SelectionCount</c>, written from whichever ListBox last raised
/// SelectionChanged, was drawn as a count of rows in exactly one place: the INACTIVE
/// footer's "{0} selected", beside the Activate button that moves the inactive list
/// alone. Select ten rows in the load order and that footer claimed ten selected while
/// its own list held none - clicking Activate then did nothing. The Sort flyout's
/// "Sort selection only" count carried the same ambiguity from the other side, because
/// Sort orders the ACTIVE list.
/// </para>
/// <para>
/// Source checks, in the shape <c>StuckStateTests</c> uses: <c>MainWindowViewModel</c>
/// is not constructible under test, and every half of this is a fact about a call site
/// or a binding rather than a value a test could read back.
/// </para>
/// </summary>
public sealed class PaneSelectionCountTests
{
    private static string MainWindowMarkup =>
        File.ReadAllText(Path.Combine(RepoPaths.AppProject, "MainWindow.axaml"));

    private static string MainWindowCode =>
        File.ReadAllText(Path.Combine(RepoPaths.AppProject, "MainWindow.axaml.cs"));

    private static string ToolbarMarkup =>
        File.ReadAllText(Path.Combine(RepoPaths.AppProject, "Views", "Shell", "ToolbarView.axaml"));

    /// <summary>The footer's number is about the pane it lives in, not the last one clicked.</summary>
    [Fact]
    public void The_inactive_footer_counts_the_inactive_pane()
    {
        var bound = Regex.Match(
            MainWindowMarkup,
            @"Text=""\{Binding (?<count>\w+), StringFormat='\{\}\{0\} selected'\}""");

        bound.Success.Should().BeTrue(
            "the inactive pane's footer still reports a selection count");

        bound.Groups["count"].Value.Should().Be("InactiveSelectionCount",
            "it sits beside Activate, which moves the INACTIVE list's selection - a count "
            + "fed by whichever list last raised SelectionChanged reports the load order's "
            + "selection over a pane that has none, next to a button that then does nothing");
    }

    /// <summary>Sort orders the load order, so the subset it names is the active pane's.</summary>
    [Fact]
    public void The_sort_flyout_counts_the_active_pane()
    {
        var markup = ToolbarMarkup;
        var at = markup.IndexOf("Sort selection only", StringComparison.Ordinal);

        at.Should().BeGreaterThan(-1, "the Sort flyout still offers the subset item");

        markup[at..Math.Min(markup.Length, at + 400)]
            .Should().Contain("{Binding ActiveSelectionCount}",
                "Sort orders the ACTIVE list; a number taken from the inactive pane names "
                + "a subset this item could never sort");
    }

    /// <summary>
    /// The counts belong to the setters that already receive the rows. Deriving one
    /// number in the shared SelectionChanged handler is what made it pane-agnostic.
    /// </summary>
    [Fact]
    public void Each_pane_setter_writes_its_own_count()
    {
        RepoPaths.HubMember("public void SetActiveSelection(IReadOnlyList<RowViewModel> rows)")
            .Should().Contain("ActiveSelectionCount = rows.Count",
                "the count has to travel with the rows it counts");

        RepoPaths.HubMember("public void SetInactiveSelection(IReadOnlyList<RowViewModel> rows)")
            .Should().Contain("InactiveSelectionCount = rows.Count",
                "the count has to travel with the rows it counts");
    }

    /// <summary>Nothing may reintroduce one count over two independent selections.</summary>
    [Fact]
    public void No_pane_agnostic_selection_count_survives()
    {
        RepoPaths.HubSource().Should().NotContain("_selectionCount",
            "a single count cannot be true for both panes at once - whichever pane reads "
            + "it is reporting the other one half the time");

        MainWindowCode.Should().NotContain("vm.SelectionCount",
            "the SelectionChanged handler is shared by both lists and cannot know which "
            + "pane a footer is about; SetActiveSelection and SetInactiveSelection do");

        MainWindowCode.Should().Contain("vm.SetActiveSelection(")
            .And.Contain("vm.SetInactiveSelection(",
                "both pushes are what carry the per-pane counts now");
    }
}
