// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class RetainedIndexTests
{
    [Fact]
    public void Dead_ends_are_left_out_and_added_to_the_node_they_hang_from()
    {
        // 0 -> 1 -> 2 -> 3 (a chain only 1 references), 1 -> 4, 0 -> 4 (4 has two referrers), 4 -> 5.
        var graph = CompressedGraph.FromEdges(6, [(0, 1), (1, 2), (2, 3), (1, 4), (0, 4), (4, 5)]);
        long[] sizes = [0, 10, 20, 30, 40, 50];

        using var index = RetainedIndex.Compute(graph, node => sizes[node], TestContext.Current.CancellationToken);

        Assert.Equal([false, false, true, true, false, true], Enumerable.Range(0, 6).Select(index.IsDeadEnd));
        Assert.Equal(3, index.KeptCount);
        Assert.Equal([150, 60, 50, 30, 90, 50], Enumerable.Range(0, 6).Select(index.Retained));
        Assert.Equal([DominatorTree.None, 0, 1, 2, 0, 4], Enumerable.Range(0, 6).Select(index.Dominator));
    }

    [Fact]
    public void A_cycle_is_never_a_dead_end()
    {
        // 0 -> 1 -> 2 -> 1: node 1 has two referrers, node 2 one, but 2 leads back to 1.
        var graph = CompressedGraph.FromEdges(3, [(0, 1), (1, 2), (2, 1)]);

        using var index = RetainedIndex.Compute(graph, static _ => 1, TestContext.Current.CancellationToken);

        Assert.Equal(3, index.KeptCount);
        Assert.Equal([3, 2, 1], Enumerable.Range(0, 3).Select(index.Retained));
    }

    [Fact]
    public void Ten_thousand_random_heaps_match_the_dominators_of_the_whole_graph()
    {
        var random = new Random(20261207);
        int mismatches = 0;
        long kept = 0;
        long nodes = 0;
        for (int round = 0; round < 10_000; round++)
        {
            int nodeCount = random.Next(1, 200);
            var graph = HeapLikeGraph(random, nodeCount);
            long[] sizes = [.. Enumerable.Range(0, nodeCount).Select(_ => (long)random.Next(1, 1000))];

            using var index = RetainedIndex.Compute(graph, node => sizes[node], TestContext.Current.CancellationToken);
            using var whole = DominatorTree.Compute(graph, TestContext.Current.CancellationToken);
            using LargeArray<long> sums = whole.SumOverDominated(node => sizes[node]);
            long[] retained = sums.Span.ToArray();

            for (int node = 0; node < nodeCount; node++)
            {
                long expected = whole.Number(node) is >= 0 and var number ? retained[number] : 0;
                if (index.Dominator(node) != whole.Dominator(node) || index.Retained(node) != expected)
                {
                    mismatches++;
                }
            }

            kept += index.KeptCount;
            nodes += nodeCount;
        }

        Assert.Equal(0, mismatches);
        Assert.InRange(kept, 1, nodes / 2);
    }

    [Fact]
    public void Removing_edges_gives_the_dominators_of_the_graph_built_without_them()
    {
        var random = new Random(20261208);
        int mismatches = 0;
        long unreachable = 0;
        for (int round = 0; round < 10_000; round++)
        {
            int nodeCount = random.Next(1, 200);
            using var graph = HeapLikeGraph(random, nodeCount);
            long[] sizes = [.. Enumerable.Range(0, nodeCount).Select(_ => (long)random.Next(1, 1000))];
            ulong[] removed = new ulong[(graph.EdgeCount + 63) >> 6];
            List<(int, int)> remaining = [];
            for (int node = 0; node < nodeCount; node++)
            {
                for (int edge = graph.Offsets[node]; edge < graph.Offsets[node + 1]; edge++)
                {
                    if (random.NextDouble() < 0.1)
                    {
                        removed[edge >> 6] |= 1UL << (edge & 63);
                    }
                    else
                    {
                        remaining.Add((node, graph.Targets[edge]));
                    }
                }
            }

            int[] offsets = new int[nodeCount + 1];
            int[] targets = new int[graph.EdgeCount - CompressedGraph.CountRemoved(removed)];
            graph.CopyWithout(removed, offsets, targets, TestContext.Current.CancellationToken);
            using var cut = RetainedIndex.Compute(new CompressedGraph(offsets, targets), node => sizes[node], TestContext.Current.CancellationToken);
            using var whole = DominatorTree.Compute(CompressedGraph.FromEdges(nodeCount, remaining), TestContext.Current.CancellationToken);
            using LargeArray<long> sums = whole.SumOverDominated(node => sizes[node]);
            long[] retained = sums.Span.ToArray();

            Assert.Equal(remaining.Count, targets.Length);
            for (int node = 0; node < nodeCount; node++)
            {
                bool live = cut.KeptNumber(node) >= 0 || cut.IsDeadEnd(node);
                unreachable += live ? 0 : 1;
                long expected = whole.Number(node) is >= 0 and var number ? retained[number] : 0;
                if (live != whole.Number(node) >= 0 || cut.Retained(node) != expected || cut.Dominator(node) != whole.Dominator(node))
                {
                    mismatches++;
                }
            }
        }

        Assert.Equal(0, mismatches);
        Assert.True(unreachable > 0);
    }

    // Like a heap: a spanning tree from node 0, a few shared objects that many reference (types, back pointers),
    // some cycles, and unreachable nodes.
    private static CompressedGraph HeapLikeGraph(Random random, int nodeCount)
    {
        List<(int, int)> edges = [];
        for (int node = 1; node < nodeCount; node++)
        {
            if (random.NextDouble() < 0.95)
            {
                edges.Add((random.Next(Math.Max(0, node - 20), node), node));
            }
        }

        int shared = random.Next(0, Math.Max(1, nodeCount / 20));
        for (int i = 0; i < shared; i++)
        {
            int target = random.Next(nodeCount);
            for (int j = random.Next(1, 4); j > 0; j--)
            {
                edges.Add((random.Next(nodeCount), target));
            }
        }

        var shuffled = edges.ToArray();
        random.Shuffle(shuffled);
        return CompressedGraph.FromEdges(nodeCount, shuffled);
    }
}
