// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Tests.Graphs;

namespace DumpMiner.Tests.Analysis;

public sealed class DominatorTreeTests
{
    [Fact]
    public void A_node_with_two_paths_is_dominated_by_where_they_split()
    {
        // 0 -> 1 -> 2 -> 4, 1 -> 3 -> 4, 4 -> 5
        var graph = CompressedGraph.FromEdges(6, [(0, 1), (1, 2), (1, 3), (2, 4), (3, 4), (4, 5)]);

        using var tree = DominatorTree.Compute(graph, TestContext.Current.CancellationToken);

        Assert.Equal([DominatorTree.None, 0, 1, 1, 1, 4], Enumerable.Range(0, 6).Select(tree.Dominator));
        Assert.True(tree.Dominates(1, 5));
        Assert.False(tree.Dominates(2, 4));
    }

    [Fact]
    public void A_doubly_linked_list_is_dominated_by_its_head()
    {
        // 0 -> head (1); nodes 1..n linked both ways, the tail also points back to the head.
        const int Count = 2_000;
        List<(int, int)> edges = [(0, 1)];
        for (int node = 1; node < Count; node++)
        {
            edges.Add((node, node + 1));
            edges.Add((node + 1, node));
        }

        edges.Add((1, Count));

        using var tree = DominatorTree.Compute(CompressedGraph.FromEdges(Count + 1, edges), TestContext.Current.CancellationToken);

        Assert.All(Enumerable.Range(2, Count - 1), node => Assert.Equal(1, tree.Dominator(node)));
    }

    [Fact]
    public void Unreachable_nodes_have_no_dominator()
    {
        var graph = CompressedGraph.FromEdges(4, [(0, 1), (2, 3), (3, 1)]);

        using var tree = DominatorTree.Compute(graph, TestContext.Current.CancellationToken);

        Assert.Equal(2, tree.ReachableCount);
        Assert.False(tree.IsReachable(2));
        Assert.Equal(DominatorTree.None, tree.Dominator(3));
        Assert.Equal(0, tree.Dominator(1));
    }

    [Fact]
    public void A_long_chain_does_not_overflow_the_stack()
    {
        const int Count = 1_000_000;
        var graph = CompressedGraph.FromEdges(Count, Enumerable.Range(0, Count - 1).Select(static n => (n, n + 1)));

        using var tree = DominatorTree.Compute(graph, TestContext.Current.CancellationToken);

        Assert.Equal(Count - 2, tree.Dominator(Count - 1));
    }

    [Fact]
    public void Ten_thousand_random_graphs_match_the_definition()
    {
        var random = new Random(20261206);
        int mismatches = 0;
        for (int round = 0; round < 10_000; round++)
        {
            int nodeCount = random.Next(1, 40);
            double density = random.NextDouble() * 3;
            var graph = RandomGraph(random, nodeCount, density);

            using var tree = DominatorTree.Compute(graph, TestContext.Current.CancellationToken);
            int[] expected = DefinitionDominators(graph);

            for (int node = 0; node < nodeCount; node++)
            {
                if (tree.Dominator(node) != expected[node])
                {
                    mismatches++;
                }
            }
        }

        Assert.Equal(0, mismatches);
    }

    [Fact]
    public void Large_random_graphs_match_an_iterative_algorithm()
    {
        var random = new Random(7);
        for (int round = 0; round < 20; round++)
        {
            int nodeCount = random.Next(10_000, 50_000);
            var graph = RandomGraph(random, nodeCount, density: 1 + (random.NextDouble() * 2));

            using var tree = DominatorTree.Compute(graph, TestContext.Current.CancellationToken);
            int[] expected = IterativeDominators.Compute(graph);

            Assert.Equal(expected, Enumerable.Range(0, nodeCount).Select(tree.Dominator));
        }
    }

    // Mostly a spanning structure from node 0, like a heap, with extra random edges that create sharing, cycles,
    // self loops, parallel edges and unreachable nodes.
    private static CompressedGraph RandomGraph(Random random, int nodeCount, double density)
    {
        List<(int, int)> edges = [];
        for (int node = 1; node < nodeCount; node++)
        {
            if (random.NextDouble() < 0.9)
            {
                edges.Add((random.Next(node), node));
            }
        }

        int extra = (int)(nodeCount * density);
        for (int i = 0; i < extra; i++)
        {
            edges.Add((random.Next(nodeCount), random.Next(nodeCount)));
        }

        // Shuffle so the edge order, which decides the search order, is not the creation order.
        var shuffled = edges.ToArray();
        random.Shuffle(shuffled);
        return CompressedGraph.FromEdges(nodeCount, shuffled);
    }

    // The immediate dominator from the definition: d dominates v when v cannot be reached without d; the immediate
    // one is the dominator that every other strict dominator of v dominates.
    private static int[] DefinitionDominators(CompressedGraph graph)
    {
        int count = graph.NodeCount;
        bool[] reachable = Reach(graph, removed: -1);
        var dominators = new List<int>[count];
        for (int node = 0; node < count; node++)
        {
            dominators[node] = [];
        }

        for (int removed = 1; removed < count; removed++)
        {
            bool[] without = Reach(graph, removed);
            for (int node = 0; node < count; node++)
            {
                if (node != removed && reachable[node] && !without[node])
                {
                    dominators[node].Add(removed);
                }
            }
        }

        int[] result = new int[count];
        for (int node = 0; node < count; node++)
        {
            result[node] = node == 0 || !reachable[node]
                ? DominatorTree.None
                : dominators[node].Count == 0 ? 0 : dominators[node].Single(d => dominators[node].All(other => other == d || dominators[d].Contains(other)));
        }

        return result;
    }

    private static bool[] Reach(CompressedGraph graph, int removed)
    {
        bool[] seen = new bool[graph.NodeCount];
        if (removed == 0)
        {
            return seen;
        }

        Stack<int> pending = new([0]);
        seen[0] = true;
        while (pending.TryPop(out int node))
        {
            foreach (int target in graph.Successors(node))
            {
                if (target != removed && !seen[target])
                {
                    seen[target] = true;
                    pending.Push(target);
                }
            }
        }

        return seen;
    }
}
