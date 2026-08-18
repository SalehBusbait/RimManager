using FluentAssertions;
using RimManager.Core.Domain;
using RimManager.Core.Sorting;
using Xunit;
using static RimManager.Core.Tests.Sorting.SortFixtures;

namespace RimManager.Core.Tests.Sorting;

public sealed class ModSorterTests
{
    private static readonly ModSorter Sorter = new();

    [Fact]
    public void Respects_a_simple_ordering_edge()
    {
        var mods = new[] { Mod("z.b"), Mod("z.a") };   // input order b, a
        var rules = Edges(("z.a", "z.b"));             // a must load before b

        Order(Sorter.Sort(mods, rules)).Should().Equal("z.a", "z.b");
    }

    [Fact]
    public void Orders_by_tier_regardless_of_input_order()
    {
        var mods = new[]
        {
            Mod("some.mod"),
            Mod("brrainz.harmony"),
            Mod("ludeon.rimworld", ModSource.Core),
            Mod("ludeon.rimworld.royalty", ModSource.Dlc),
        };

        Order(Sorter.Sort(mods, NoRules()))
            .Should().Equal("brrainz.harmony", "ludeon.rimworld", "ludeon.rimworld.royalty", "some.mod");
    }

    [Fact]
    public void Drops_edges_that_violate_hard_tiering()
    {
        // A normal mod claims to load before Core — impossible under hard tiering.
        var mods = new[] { Mod("some.mod"), Mod("ludeon.rimworld", ModSource.Core) };
        var rules = Edges(("some.mod", "ludeon.rimworld"));

        var result = Sorter.Sort(mods, rules);

        Order(result).Should().Equal("ludeon.rimworld", "some.mod");
        result.DroppedForTier.Should().ContainSingle();
        result.AppliedEdges.Should().BeEmpty();
    }

    [Fact]
    public void Stable_tiebreak_preserves_input_order_when_unconstrained()
    {
        var mods = new[] { Mod("z.one"), Mod("a.two"), Mod("m.three") };

        // No rules, same tier -> current position wins, so input order is preserved.
        Order(Sorter.Sort(mods, NoRules())).Should().Equal("z.one", "a.two", "m.three");
    }

    [Fact]
    public void Output_is_a_permutation_of_the_input()
    {
        var mods = new[] { Mod("a"), Mod("b"), Mod("c"), Mod("d") };
        var rules = Edges(("c", "a"), ("d", "b"));

        Order(Sorter.Sort(mods, rules)).Should().BeEquivalentTo("a", "b", "c", "d");
    }

    [Fact]
    public void Detects_and_breaks_a_two_cycle_still_producing_a_full_order()
    {
        var mods = new[] { Mod("a"), Mod("b") };
        var rules = Edges(("a", "b"), ("b", "a"));

        var result = Sorter.Sort(mods, rules);

        result.HasCycles.Should().BeTrue();
        result.Cycles.Should().ContainSingle();
        result.BrokenEdges.Should().ContainSingle();
        Order(result).Should().BeEquivalentTo("a", "b");
    }

    [Fact]
    public void Cycle_breaking_is_deterministic()
    {
        var mods = new[] { Mod("a"), Mod("b"), Mod("c") };
        var rules = Edges(("a", "b"), ("b", "c"), ("c", "a"));

        var r1 = Sorter.Sort(mods, rules);
        var r2 = Sorter.Sort(mods, rules);

        Order(r1).Should().Equal(Order(r2));
        r1.BrokenEdges[0].Edge.Should().Be(r2.BrokenEdges[0].Edge);
    }
    /// <summary>
    /// What the existing cycle tests missed. Cycle members are blocked, so they are never
    /// in `ready`; the drain emptied `ready` before the stall handler ever ran, which put
    /// every unblocked mod of every LATER tier ahead of them. A tangled pair of Normal mods
    /// came out behind a loadBottom one — tiers going backwards in the output is the single
    /// thing hard tiering exists to prevent, and Tier.cs says so in its own doc comment.
    /// </summary>
    [Fact]
    public void A_cycle_never_pushes_its_own_tier_behind_a_later_one()
    {
        var mods = new[] { Mod("z.bottom"), Mod("n.a"), Mod("n.b") };
        var rules = EdgesWithBottom("z.bottom", ("n.a", "n.b"), ("n.b", "n.a"));

        var result = Sorter.Sort(mods, rules);

        result.HasCycles.Should().BeTrue("the contradiction is still detected, not silently resolved");
        result.Tiers[ModId.From("z.bottom")].Should().Be(Tier.Bottom);
        result.Order.Select(id => (int)result.Tiers[id]).Should()
            .BeInAscendingOrder("hard tiering outranks every rule, cycles included");
        Order(result).Should().Equal("n.a", "n.b", "z.bottom");
    }

    /// <summary>
    /// The mirror case: it is the EARLIER tier that is stuck in the cycle, so the later
    /// tier gets emitted while the cycle sits blocked. A mod declaring it loads before the
    /// game is PreCore (ordinal 0), so this is a cycle two whole tiers above Normal.
    /// </summary>
    [Fact]
    public void A_cycle_in_an_earlier_tier_is_broken_before_a_later_tier_is_placed()
    {
        var mods = new[]
        {
            Mod("some.normal"),
            Mod("pre.a", loadBefore: ["ludeon.rimworld"]),   // PreCore
            Mod("pre.b", loadBefore: ["ludeon.rimworld"]),   // PreCore
        };
        var rules = Edges(("pre.a", "pre.b"), ("pre.b", "pre.a"));

        var result = Sorter.Sort(mods, rules);

        result.Order.Select(id => (int)result.Tiers[id]).Should().BeInAscendingOrder();
        Order(result).Should().Equal("pre.a", "pre.b", "some.normal");
        result.Cycles.Should().ContainSingle();
        result.BrokenEdges.Should().ContainSingle();
    }

    /// <summary>
    /// The other half of the same defect, with no second tier in play at all — which is the
    /// common real case, since a 550-mod list is overwhelmingly Normal. Once its cycle is
    /// broken a mod is placed by the ordinary priority rule, not swept behind every
    /// unconstrained mod because the break only happened once the loop ran dry.
    /// </summary>
    [Fact]
    public void A_broken_cycle_is_placed_in_position_not_at_the_end()
    {
        var mods = new[] { Mod("a"), Mod("b"), Mod("c"), Mod("d") };
        var rules = Edges(("a", "b"), ("b", "a"));

        Order(Sorter.Sort(mods, rules)).Should().Equal("a", "b", "c", "d");
    }

    /// <summary>
    /// The walk ignores cross-tier edges because the tier partition already satisfies them —
    /// but they must stay in AppliedEdges, which ModListValidator.CheckOrder scans against
    /// the user's CURRENT order and SortResult.Explain reads for "loads before/after".
    /// Trimming them to "match" the sort graph would kill both, in silence.
    /// </summary>
    [Fact]
    public void A_cross_tier_edge_is_still_applied_and_still_honoured()
    {
        var mods = new[] { Mod("n.z"), Mod("pre.a", loadBefore: ["ludeon.rimworld"]) };
        var rules = Edges(("pre.a", "n.z"));

        var result = Sorter.Sort(mods, rules);

        result.AppliedEdges.Should().ContainSingle();
        result.DroppedForTier.Should().BeEmpty("PreCore before Normal is the tier order, not a violation");
        Order(result).Should().Equal("pre.a", "n.z");
    }

    /// <summary>
    /// Constraint #6 was property-tested on acyclic input only. While the break happened
    /// mid-walk, the second sort saw different positions and could stall somewhere else;
    /// resolving the cycle before anything is placed makes the cycle path a function of the
    /// graph alone, so re-sorting the output is the identity — and the edge that gave way is
    /// the same one, which is what keeps the cycle picture stable on screen.
    /// </summary>
    [Fact]
    public void Sorting_a_list_that_contains_a_cycle_is_idempotent()
    {
        var mods = new[] { Mod("z.bottom"), Mod("n.a"), Mod("n.b"), Mod("n.c") };
        var rules = EdgesWithBottom("z.bottom", ("n.a", "n.b"), ("n.b", "n.a"), ("n.c", "n.a"));

        var once = Sorter.Sort(mods, rules);
        var twice = Sorter.Sort([.. once.Order.Select(id => Mod(id.Value))], rules);

        Order(once).Should().Equal("n.c", "n.a", "n.b", "z.bottom");
        Order(twice).Should().Equal(Order(once), "sorting an already-sorted list is a no-op");
        twice.BrokenEdges[0].Edge.Should().Be(once.BrokenEdges[0].Edge,
            "the same edge must give way on every re-sort");
    }

    /// <summary>
    /// Two independent cycles are both reported, one CycleReport paired with one BrokenEdge
    /// at the same index — WarningsPresenter builds a CYCLES row per broken edge and
    /// MainWindowViewModel.Warnings.cs indexes BrokenEdges by that row's CycleIndex.
    /// </summary>
    [Fact]
    public void Two_independent_cycles_are_each_reported_with_the_edge_that_gave_way()
    {
        var mods = new[] { Mod("m.a"), Mod("m.b"), Mod("m.y"), Mod("m.z") };
        var rules = Edges(("m.a", "m.b"), ("m.b", "m.a"), ("m.y", "m.z"), ("m.z", "m.y"));

        var result = Sorter.Sort(mods, rules);

        result.Cycles.Should().HaveCount(2);
        result.BrokenEdges.Should().HaveCount(2, "one edge per cycle, index-aligned with Cycles");
        Order(result).Should().Equal("m.a", "m.b", "m.y", "m.z");
    }

}
