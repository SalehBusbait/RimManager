using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using RimManager.App.ViewModels;
using RimManager.Core.Domain;
using RimManager.Core.Sorting;
using RimManager.Core.Validation;
using Xunit;

namespace RimManager.App.Tests;

/// <summary>
/// The Warnings dock against the two things it cannot see about itself: whether the
/// verb it prints is one the hub can actually run, and whether the detail panel is
/// re-read when the inputs it computes from are swapped underneath it.
/// <para>
/// Both shipped broken. A duplicate.packageId row rendered FIX "Compare" — a real,
/// enabled button with no case in RunWarningFix and no arm in FixTipFor, so the click
/// did nothing under an empty tooltip. And a Sort that kept the selection restored the
/// SAME WarningEntry reference, so SetProperty suppressed PropertyChanged and the panel
/// went on showing pre-sort positions; SelectionText was already re-raised by hand in
/// Regroup for exactly that reason, and Detail was forgotten beside it.
/// </para>
/// </summary>
public sealed class WarningsWiringTests
{
    private static readonly ModId Subject = ModId.From("a.subject");
    private static readonly ModId Related = ModId.From("b.related");

    private static readonly Dictionary<ModId, string> Names = new()
    {
        [Subject] = "Rimefeller",
        [Related] = "Rimatomics",
    };

    private static ValidationIssue Order() => new(
        ValidationSeverity.Warning, IssueCodes.OrderViolated,
        $"'{Subject.Display}' should load before '{Related.Display}' (About/LoadAfter) but currently loads after it.",
        Subject, Related, DeclaredBy: Subject);

    private static SortResult SortWithBrokenEdge()
    {
        ImmutableArray<ModId> cycle = [Subject, Related];
        var edge = new OrderingEdge(
            Related, Subject, new RuleProvenance(RuleSource.Community, RuleType.LoadAfter));

        return new SortResult(
            cycle,
            ImmutableDictionary<ModId, Tier>.Empty,
            [],
            [],
            [new CycleReport(cycle)],
            [new BrokenEdge(edge, cycle)]);
    }

    /// <summary>
    /// Every verb a row can render, taken from the presenter over every issue code plus
    /// a broken edge and a duplicate — never a hand-written list, or the guard agrees
    /// with itself and a new code that invents a fourth verb walks straight past it.
    /// </summary>
    private static ImmutableArray<string> EveryVerbTheDockCanRender()
    {
        var codes = typeof(IssueCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);

        var issues = codes
            .Select(code => new ValidationIssue(
                ValidationSeverity.Warning, code,
                $"'{Subject.Display}' should load before '{Related.Display}'.",
                Subject, Related))
            .ToArray();

        var entries = WarningsPresenter.BuildIssues(
            issues,
            SortWithBrokenEdge(),
            [new ModWarning(WarningSeverity.Warning, "duplicate.packageId", "two folders", Subject)],
            Names);

        return [.. entries.Where(e => e.HasFix).Select(e => e.Fix).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// HasFix is what renders the button, and the button is bound to
    /// RunWarningFixCommand. A verb the switch does not name is therefore an enabled
    /// control that eats the click — the exact shape "Compare" shipped in, on a row the
    /// presenter itself calls normal when you keep both a Workshop copy and a local edit.
    /// </summary>
    [Fact]
    public void Every_fix_verb_the_dock_can_render_is_run_by_the_hub_and_carries_a_tip()
    {
        var run = RepoPaths.HubMember("private void RunWarningFix(WarningEntry? entry)");
        var verbs = EveryVerbTheDockCanRender();

        verbs.Should().NotBeEmpty("the presenter must still be producing fix buttons");

        foreach (var verb in verbs)
        {
            run.Should().Contain($"case \"{verb}\":",
                $"a row rendering FIX \"{verb}\" gets a real, enabled button — with no "
                + "case in RunWarningFix the click silently does nothing");

            WarningsPresenter.FixTipFor(verb).Should().NotBeEmpty(
                $"\"{verb}\" has to say what it will do before the click; a missing arm "
                + "in FixTipFor renders the button under an empty tooltip");
        }
    }

    /// <summary>
    /// The defect: Populate swaps the position lookup, then Regroup restores the
    /// selection by assigning the same instance, so SetProperty suppresses the event and
    /// the detail pane keeps the positions the list had BEFORE the sort.
    /// <para>
    /// Asserted as a notification, not a value — see "assert the notification, not the
    /// value". Reading vm.Detail re-evaluates live and gives the right answer either
    /// way, which is precisely why this survived: it only shows on screen.
    /// </para>
    /// </summary>
    [Fact]
    public void A_revalidation_that_keeps_the_selection_still_announces_the_detail_panel()
    {
        var position = 12;
        int? PositionOf(ModId id) => id == Subject ? position : null;

        var vm = new WarningsViewModel();
        vm.Populate([Order()], [], PositionOf, Names, "on scan");

        vm.Selected = vm.Rows.First(r => !r.IsGroupHeader);
        vm.Detail.Affected[0].Index.Should().Be("12",
            "the test is meaningless unless the panel really was showing the old position");

        var raised = new List<string>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? string.Empty);

        position = 1;   // the sort moved it to the top of the order
        vm.Populate([Order()], [], PositionOf, Names, "after Sort");

        vm.Selected.Should().NotBeNull("the same warning survived the sort");
        raised.Should().NotContain(nameof(WarningsViewModel.Selected),
            "the selection is restored by assigning the same instance, which is exactly "
            + "why NotifyPropertyChangedFor cannot carry Detail here");

        raised.Should().Contain(nameof(WarningsViewModel.Detail));
        raised.Should().Contain(nameof(WarningsViewModel.HasChain));
        raised.Should().Contain(nameof(WarningsViewModel.HasChainNote));
    }

    /// <summary>
    /// RecordSort is public and swaps the SortResult the cycle chain is built from. The
    /// hub validating straight afterwards is what hid this; a caller that only records
    /// left the chain describing the previous sort.
    /// </summary>
    [Fact]
    public void Recording_a_new_sort_announces_the_detail_panel()
    {
        var vm = new WarningsViewModel();
        vm.Populate([Order()], [], _ => null, Names, "on scan");
        vm.Selected = vm.Rows.First(r => !r.IsGroupHeader);

        var raised = new List<string>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? string.Empty);

        vm.RecordSort(SortWithBrokenEdge());

        raised.Should().Contain(nameof(WarningsViewModel.Detail));
    }
}