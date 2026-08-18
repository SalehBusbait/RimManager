using System.Collections.Immutable;
using RimManager.Core.Domain;

namespace RimManager.Core.Sorting;

/// <summary>
/// The deterministic topological sorter (spec §4.4). Priority-Kahn per tier: among
/// nodes that are free to place, pick by <c>(tier, current position, packageId)</c>.
/// Tiering dominates (edges violating it are dropped, and each tier is drained
/// before the next one opens); cycles are detected and broken deterministically —
/// and broken BEFORE placement begins, so hard tiering governs a cycle's members
/// too — so a complete order is always produced.
/// </summary>
/// <remarks>
/// Determinism &amp; idempotence (constraint #6) come from the total-order
/// comparator: sorting an already-sorted list reproduces it, and sorting twice is
/// a no-op. Both are covered by property tests.
/// </remarks>
public sealed class ModSorter
{
    /// <param name="suppressions">
    /// Edges the user has chosen to drop, from the Warnings detail panel or the cycle
    /// graph ("Drop a different edge…"). They are removed before the graph is built,
    /// so the sorter then breaks whatever cycle remains — which is exactly what makes
    /// "break this one instead" work. Suppressing an edge that is not in a cycle is
    /// harmless; it just relaxes a constraint.
    /// </param>
    public SortResult Sort(
        IReadOnlyList<Mod> activeMods, RuleSet rules, EdgeSuppressions? suppressions = null)
    {
        var ids = activeMods.Select(m => m.PackageId).ToImmutableArray();
        var position = new Dictionary<ModId, int>(ids.Length);
        for (int i = 0; i < ids.Length; i++) position[ids[i]] = i;

        var tiers = ImmutableDictionary.CreateRange(activeMods.Select(m =>
            new KeyValuePair<ModId, Tier>(m.PackageId, TierAssigner.Assign(m, rules))));

        // Split rule edges three ways: suppressed by the user, dropped because they
        // violate hard tiering, and applied. User suppression is checked first — an
        // explicit choice outranks both the tier rule and the automatic cycle break.
        var applied = ImmutableArray.CreateBuilder<OrderingEdge>();
        var dropped = ImmutableArray.CreateBuilder<DroppedEdge>();
        var suppressed = ImmutableArray.CreateBuilder<DroppedEdge>();

        foreach (var edge in rules.Edges)
        {
            if (!tiers.ContainsKey(edge.Before) || !tiers.ContainsKey(edge.After)) continue;

            if (suppressions is { } s && s.Contains(edge))
            {
                suppressed.Add(new DroppedEdge(edge,
                    $"suppressed by you: {edge.Before.Display} → {edge.After.Display}"));
            }
            else if ((int)tiers[edge.Before] > (int)tiers[edge.After])
            {
                dropped.Add(new DroppedEdge(edge,
                    $"rule would load {edge.Before.Display} (tier {tiers[edge.Before]}) before " +
                    $"{edge.After.Display} (tier {tiers[edge.After]}), violating hard tiering"));
            }
            else
            {
                applied.Add(edge);
            }
        }

        var (order, cycles, broken) = TopologicalSort(ids, applied.ToImmutable(), tiers, position);

        return new SortResult(
            order, tiers, applied.ToImmutable(), dropped.ToImmutable(), cycles, broken,
            suppressed.ToImmutable());
    }

    private static (ImmutableArray<ModId> order, ImmutableArray<CycleReport> cycles, ImmutableArray<BrokenEdge> broken)
        TopologicalSort(
            ImmutableArray<ModId> ids,
            ImmutableArray<OrderingEdge> edges,
            ImmutableDictionary<ModId, Tier> tiers,
            Dictionary<ModId, int> position)
    {
        // Tier-ordered by CONSTRUCTION — a tier is drained completely before the next one
        // starts — and cycles are resolved BEFORE anything is placed.
        //
        // It used to be tier-ordered only by luck. One global priority-Kahn walk whose
        // inner drain emptied `ready` before the stall handler ever ran, and a cycle's
        // members are blocked by definition, so they are never in `ready` at all: the
        // drain therefore emitted every unblocked mod of EVERY tier first and appended the
        // tangle at the end. A loadBottom mod (Tier.Bottom, 5) came out ahead of two
        // Normal mods (4) whose rules contradict each other — which is the one thing hard
        // tiering exists to prevent, in Tier.cs's own words. Monotonicity was an emergent
        // property of the comparator on an ACYCLIC graph, and a cycle is exactly the case
        // where the graph is not acyclic.
        //
        // Two facts make the tier split exact rather than an approximation. Both rest on
        // Sort() having already dropped every edge whose Before sits in a LATER tier than
        // its After, so every APPLIED edge runs earlier-tier to later-or-equal tier. That
        // filter is load-bearing here and is pinned by
        // ModSorterTests.Drops_edges_that_violate_hard_tiering — if it is ever loosened,
        // this partition will silently IGNORE a backwards cross-tier edge instead of
        // honouring it, so loosen the filter and this method has to change with it.
        //
        //   1. A cross-tier edge is satisfied by the tier order alone, so it constrains
        //      nothing the partition does not already guarantee and never enters the walk.
        //      It STAYS in SortResult.AppliedEdges — it IS applied. ModListValidator
        //      .CheckOrder checks the user's CURRENT order against that array and
        //      SortResult.Explain builds LoadsAfter/LoadsBefore from it; trimming it there
        //      to "match" the sort graph would silently stop reporting cross-tier
        //      violations and strip cross-tier links out of "explain this order".
        //   2. Every cycle lies wholly inside one tier: v1 -> ... -> vk -> v1 forces
        //      tier(v1) <= ... <= tier(vk) <= tier(v1), so all of them are equal. Ignoring
        //      cross-tier edges destroys no cycle, and a per-tier search finds exactly what
        //      a whole-graph search would.
        //
        // Acyclic input comes out byte-identical to the old walk: a tier-T node's live
        // predecessors are all tier <= T, every tier < T is fully emitted before T's window
        // opens, so "globally ready" and "ready within this tier" coincide — and the
        // comparator's tier term is constant inside a group, so it picks the same node at
        // every step.
        var comparer = Comparer<ModId>.Create((a, b) =>
        {
            int t = ((int)tiers[a]).CompareTo((int)tiers[b]);
            if (t != 0) return t;
            int p = position[a].CompareTo(position[b]);
            if (p != 0) return p;
            return string.CompareOrdinal(a.Value, b.Value);
        });

        var order = ImmutableArray.CreateBuilder<ModId>(ids.Length);
        var cycles = ImmutableArray.CreateBuilder<CycleReport>();
        var broken = ImmutableArray.CreateBuilder<BrokenEdge>();

        // GroupBy keeps input order inside a group and OrderBy is stable over distinct
        // integer keys, so group order and membership order are decided by `ids` alone.
        // Nothing below iterates a hash-ordered collection into the output —
        // ModId.GetHashCode is randomised per process.
        foreach (var group in ids.GroupBy(id => (int)tiers[id]).OrderBy(g => g.Key))
        {
            var members = group.ToList();
            var inTier = members.ToHashSet();

            var successors = members.ToDictionary(id => id, _ => new List<ModId>());
            var live = new HashSet<(ModId, ModId)>();
            foreach (var e in edges)
            {
                if (!inTier.Contains(e.Before) || !inTier.Contains(e.After)) continue;   // cross-tier: already implied
                if (live.Add((e.Before, e.After))) successors[e.Before].Add(e.After);
            }

            // Sorted once, here, rather than inside every DFS visit. Kahn does not care
            // about successor order — readiness is decided by in-degree and placement by
            // the comparator — but the cycle search needs a fixed one to stay deterministic.
            foreach (var n in members)
            {
                successors[n].Sort(static (a, b) => string.CompareOrdinal(a.Value, b.Value));
            }

            // Phase 1: make the tier acyclic BEFORE anything is placed. Breaking on a Kahn
            // stall meant the walk had already emitted every unconstrained mod, so a cycle's
            // members were swept to the end of the list instead of competing for position
            // like everyone else — the same defect as above, visible even in a single-tier
            // list. A cycle is a property of the graph, not of how far the walk happened to
            // get, and finding it before placement also makes the reported cycle (and so the
            // edge that gives way) independent of the current positions.
            //
            // Terminates: each pass removes one edge from a finite set.
            while (FindCycle(members, successors, live) is { } cyclePath)
            {
                var edge = ChooseEdgeToBreak(cyclePath, edges, position);

                cycles.Add(new CycleReport([.. cyclePath]));
                broken.Add(new BrokenEdge(edge, [.. cyclePath]));

                live.Remove((edge.Before, edge.After));
            }

            // Phase 2: priority-Kahn over a subgraph that is now acyclic, so it cannot
            // stall. The outer retry loop and the `emitted` set went with the stall handler
            // — on a DAG a node's in-degree reaches zero exactly once, and never after it
            // has been emitted.
            var indegree = members.ToDictionary(id => id, _ => 0);
            foreach (var n in members)
            {
                foreach (var succ in successors[n])
                {
                    if (live.Contains((n, succ))) indegree[succ]++;
                }
            }

            var ready = new SortedSet<ModId>(comparer);
            foreach (var id in members)
            {
                if (indegree[id] == 0) ready.Add(id);
            }

            int placed = 0;
            while (ready.Count > 0)
            {
                var n = ready.Min;
                ready.Remove(n);
                order.Add(n);
                placed++;

                foreach (var succ in successors[n])
                {
                    if (!live.Contains((n, succ))) continue;
                    if (--indegree[succ] == 0) ready.Add(succ);
                }
            }

            // Phase 1 guarantees placed == members.Count. Kept anyway: the output being a
            // permutation of the input is load-bearing everywhere downstream, and a mod
            // silently missing from ModsConfig.xml is a far worse failure than an odd
            // position.
            if (placed != members.Count)
            {
                foreach (var id in members.Where(id => indegree[id] > 0).OrderBy(id => id, comparer))
                {
                    order.Add(id);
                }
            }
        }

        return (order.ToImmutable(), cycles.ToImmutable(), broken.ToImmutable());
    }

    /// <summary>
    /// Deterministic DFS over one tier's live subgraph; returns the node path of the first
    /// cycle found, or <c>null</c> when the subgraph is acyclic.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Start order is by packageId — never by position, never by hash — so the same graph
    /// always yields the same cycle, which is half of what keeps the broken edge stable
    /// across re-sorts. It no longer takes an <c>emitted</c> set: it now runs before
    /// anything is placed, so the cycle it names is a function of the graph rather than of
    /// how far the walk had got.
    /// </para>
    /// <para>
    /// Returning <c>null</c> rather than the old single-node <c>[remaining[0]]</c> fallback
    /// removes a latent throw: a one-node "cycle" has no closing edge, so
    /// <see cref="ChooseEdgeToBreak"/>'s trailing <c>First()</c> would have thrown on an
    /// empty sequence. Every path returned here closes on a real traversed back-edge.
    /// </para>
    /// <para>
    /// The finished-node guard on the start loop matters now that this runs over a whole
    /// tier rather than a small stalled remnant — without it a node reachable by several
    /// paths is re-entered and re-walked from scratch on every start.
    /// </para>
    /// </remarks>
    private static List<ModId>? FindCycle(
        List<ModId> members,
        Dictionary<ModId, List<ModId>> successors,
        HashSet<(ModId, ModId)> live)
    {
        var state = new Dictionary<ModId, int>(members.Count);   // 0 = unvisited, 1 = on-stack, 2 = done
        var stack = new List<ModId>();

        foreach (var start in members.OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            if (state.GetValueOrDefault(start) != 0) continue;
            if (Dfs(start) is { } cycle) return cycle;
        }

        return null;

        List<ModId>? Dfs(ModId node)
        {
            state[node] = 1;
            stack.Add(node);

            foreach (var succ in successors[node])
            {
                if (!live.Contains((node, succ))) continue;

                var s = state.GetValueOrDefault(succ);
                if (s == 1) return [.. stack.Skip(stack.IndexOf(succ))];   // back-edge: the cycle
                if (s == 0 && Dfs(succ) is { } found) return found;
            }

            stack.RemoveAt(stack.Count - 1);
            state[node] = 2;
            return null;
        }
    }

    /// <summary>
    /// Chooses which edge of a cycle to remove: lowest rule precedence first (break
    /// About before community before user), then the most "backwards" edge relative
    /// to current order, then by packageId — all deterministic.
    /// </summary>
    private static OrderingEdge ChooseEdgeToBreak(
        List<ModId> cyclePath, ImmutableArray<OrderingEdge> edges, Dictionary<ModId, int> position)
    {
        var byPair = edges
            .GroupBy(e => (e.Before, e.After))
            .ToDictionary(g => g.Key, g => g.First());

        var cycleEdges = new List<OrderingEdge>();
        for (int i = 0; i < cyclePath.Count; i++)
        {
            var before = cyclePath[i];
            var after = cyclePath[(i + 1) % cyclePath.Count];
            if (byPair.TryGetValue((before, after), out var e)) cycleEdges.Add(e);
        }

        return cycleEdges
            .OrderBy(e => (int)e.Provenance.Source)
            .ThenByDescending(e => position[e.Before] - position[e.After])
            .ThenBy(e => e.Before.Value, StringComparer.Ordinal)
            .ThenBy(e => e.After.Value, StringComparer.Ordinal)
            .First();
    }
}
