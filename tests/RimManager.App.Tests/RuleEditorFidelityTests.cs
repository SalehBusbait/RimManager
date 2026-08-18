using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using RimManager.App.ViewModels;
using RimManager.Core.Domain;
using RimManager.Core.Rules;
using RimManager.Core.Sorting;
using Xunit;

namespace RimManager.App.Tests;

/// <summary>
/// Whether the rule editor (<c>2i</c>-5) shows the rules the SORTER honours, and whether
/// it still says so after an edit. It failed at both ends.
/// <para>
/// <c>RuleGraphBuilder</c> turns every About.xml <c>loadAfter</c>, <c>loadBefore</c> and
/// <c>force*</c> declaration into an ordering edge, but the editor's rows were built from
/// the community database alone — About.xml is not a <c>LoadOrderRules</c>, it lives on the
/// mods, so no call site could pass it and none did. The most common source of ordering
/// rules on a real install was invisible in the one window that exists to explain the
/// order, and the whole locked-row design (<c>IsLocked</c>, the "locked" pill, the
/// precedence note's first clause) was reachable only from a test.
/// </para>
/// <para>
/// And <c>RuleModViewModel.HasRules</c> was computed over primary-constructor parameters
/// captured at construction, with the refresh rewriting only the count label. The "only
/// mods with rules" toggle is on by default and filters on it, so a mod you had just given
/// its first rule disappeared the moment the filter was re-applied.
/// </para>
/// </summary>
public sealed class RuleEditorFidelityTests
{
    private static ModId Id(string s) => ModId.From(s);

    private static Mod ModOf(string id, string name) => new()
    {
        PackageId = Id(id),
        Name = name,
        Source = ModSource.Workshop,
        RootPath = "/m/" + id,
    };

    private static Dictionary<ModId, Mod> Installed(params Mod[] mods) =>
        mods.ToDictionary(m => m.PackageId);

    /// <summary>The plain case: the mod's own About.xml, and nothing anywhere else.</summary>
    [Fact]
    public void A_mods_own_about_xml_declaration_reaches_the_editor()
    {
        var installed = Installed(
            ModOf("a.mod", "Alpha") with { LoadAfter = [Id("b.mod")] },
            ModOf("b.mod", "Bravo"));

        var rows = RuleEditorPresenter.RowsFor(
            Id("a.mod"), LoadOrderRules.Empty, RuleOverrides.Empty, installed);

        rows.Should().ContainSingle(
            "the sorter builds an edge from this, so the editor owes an explanation for it");
        rows[0].Other.Should().Be(Id("b.mod"));
        rows[0].Direction.Should().Be(RuleDirection.After);
        rows[0].Source.Should().Be(RuleSource.About);
        rows[0].SourceText.Should().Be("About.xml");
        rows[0].IsLocked.Should().BeTrue("somebody else's file is not the user's to edit");
        rows[0].CanDisable.Should().BeFalse();
        rows[0].CanDelete.Should().BeFalse();
    }

    /// <summary>
    /// <c>forceLoadBefore</c> is the same edge with a louder claim, and here it is declared
    /// by the OTHER mod — the two halves most easily missed.
    /// </summary>
    [Fact]
    public void A_force_rule_declared_by_another_mod_reaches_the_subjects_rows()
    {
        var installed = Installed(
            ModOf("a.mod", "Alpha"),
            ModOf("b.mod", "Bravo") with { ForceLoadBefore = [Id("a.mod")] });

        var rows = RuleEditorPresenter.RowsFor(
            Id("a.mod"), LoadOrderRules.Empty, RuleOverrides.Empty, installed);

        rows.Should().ContainSingle();
        rows[0].Other.Should().Be(Id("b.mod"));
        rows[0].Direction.Should().Be(RuleDirection.After,
            "Bravo loading before Alpha means Alpha loads after Bravo");
        rows[0].Source.Should().Be(RuleSource.About);
    }

    /// <summary>
    /// One relationship is still one row. The database restating what the author already
    /// declared must not double it, and the stronger source is the one that names it.
    /// </summary>
    [Fact]
    public void A_community_rule_restating_an_about_rule_stays_one_row()
    {
        var installed = Installed(
            ModOf("a.mod", "Alpha") with { LoadAfter = [Id("b.mod")] },
            ModOf("b.mod", "Bravo"));

        var community = new LoadOrderRules(new Dictionary<ModId, ModRules>
        {
            [Id("a.mod")] = new() { LoadAfter = [new RuleRef(Id("b.mod"), "restated")] },
        }.ToImmutableDictionary());

        var rows = RuleEditorPresenter.RowsFor(
            Id("a.mod"), community, RuleOverrides.Empty, installed);

        rows.Should().ContainSingle("two sources agreeing is one relationship, not two rules");
        rows[0].Source.Should().Be(RuleSource.Community);
        rows[0].CanDisable.Should().BeTrue("the governing source decides what can be done to it");
    }

    /// <summary>A mod naming itself is not a rule, and must not become a row about itself.</summary>
    [Fact]
    public void A_self_referencing_about_declaration_produces_no_row()
    {
        var installed = Installed(ModOf("a.mod", "Alpha") with { LoadAfter = [Id("a.mod")] });

        RuleEditorPresenter.RowsFor(Id("a.mod"), LoadOrderRules.Empty, RuleOverrides.Empty, installed)
            .Should().BeEmpty();
    }

    /// <summary>
    /// The filter is on by default, so a has-rules flag frozen at construction hides the
    /// mod you have just finished editing.
    /// </summary>
    [Fact]
    public async Task Adding_the_first_rule_keeps_the_mod_in_the_with_rules_only_list()
    {
        var mods = new List<Mod> { ModOf("a.mod", "Alpha"), ModOf("b.mod", "Bravo") };

        var vm = new RuleEditorViewModel(
            mods, LoadOrderRules.Empty, RuleOverrides.Empty, _ => Task.CompletedTask);
        vm.Initialise();

        var alpha = vm.Mods.Single(m => m.PackageId == Id("a.mod"));
        alpha.HasRules.Should().BeFalse("nothing declares a rule about Alpha yet");

        vm.SelectedMod = alpha;
        vm.NewRuleOther = vm.Mods.Single(m => m.PackageId == Id("b.mod"));
        await vm.AddRuleCommand.ExecuteAsync(null);

        alpha.Count.Should().Be("1");
        alpha.HasRules.Should().BeTrue("it has a rule now — the one just added");

        // Re-apply the filter, which is exactly what the user does next.
        vm.WithRulesOnly = false;
        vm.WithRulesOnly = true;

        vm.VisibleMods.Should().Contain(alpha,
            "the toggle must not hide a mod on the strength of a value captured when the "
            + "window opened");
    }
}
