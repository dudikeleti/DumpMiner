// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class RootIndexTests
{
    [Fact]
    public void Turning_a_graph_around_keeps_every_edge_once_per_reference()
    {
        // Two edges from 1 to 3, as two fields of one object that reference the same object.
        var graph = CompressedGraph.FromEdges(5, [(0, 1), (0, 2), (1, 3), (1, 3), (2, 3), (3, 4), (4, 1)]);

        using CompressedGraph reversed = graph.Reverse(TestContext.Current.CancellationToken);

        Assert.Equal([[], [0, 4], [0], [1, 1, 2], [3]], Enumerable.Range(0, 5).Select(n => reversed.Successors(n).ToArray()));
    }

    [Fact]
    public void Only_the_roots_that_reach_the_object_are_found_nearest_first()
    {
        // Node 0 is the virtual root, 1-3 roots, 4-8 objects: 1 -> 4 -> 5 -> 8, 2 -> 8, 3 -> 6 -> 7 (no way to 8).
        var graph = CompressedGraph.FromEdges(9, [(0, 1), (0, 2), (0, 3), (1, 4), (4, 5), (5, 8), (2, 8), (3, 6), (6, 7), (7, 6)]);

        (List<(int Node, int Distance)> roots, int[] toward) = Search(graph, firstObject: 4, target: 8);

        Assert.Equal([(2, 1), (1, 3)], roots);
        Assert.Equal([4, 5, 8], Chain(toward, 1, 8));
        Assert.Equal([8], Chain(toward, 2, 8));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void On_random_graphs_each_root_is_found_at_its_distance_with_a_chain_of_real_edges(int seed)
    {
        const int Roots = 8;
        const int Nodes = 400;
        var random = new Random(seed);
        List<(int, int)> edges = [.. Enumerable.Range(1, Roots).Select(root => (0, root))];
        for (int root = 1; root <= Roots; root++)
        {
            edges.AddRange(Enumerable.Range(0, random.Next(0, 4)).Select(_ => (root, random.Next(Roots + 1, Nodes))));
        }

        for (int node = Roots + 1; node < Nodes; node++)
        {
            edges.AddRange(Enumerable.Range(0, random.Next(0, 3)).Select(_ => (node, random.Next(Roots + 1, Nodes))));
        }

        var graph = CompressedGraph.FromEdges(Nodes, edges);
        for (int target = Roots + 1; target < Nodes; target += 37)
        {
            (List<(int Node, int Distance)> roots, int[] toward) = Search(graph, Roots + 1, target);

            var expected = Enumerable.Range(1, Roots).Select(root => (Node: root, Distance: Distance(graph, root, target))).Where(r => r.Distance > 0).ToList();
            Assert.Equal(expected.Order(), roots.Order());
            Assert.True(roots.Select(r => r.Distance).SequenceEqual(roots.Select(r => r.Distance).Order()), "The roots are not nearest first.");
            foreach ((int root, int distance) in roots)
            {
                int[] chain = Chain(toward, root, target);
                Assert.Equal(distance, chain.Length);
                Assert.All(chain.Prepend(root).Zip(chain), step => Assert.Contains(step.Second, graph.Successors(step.First).ToArray()));
            }
        }
    }

    private static (List<(int Node, int Distance)> Roots, int[] Toward) Search(CompressedGraph graph, int firstObject, int target)
    {
        using CompressedGraph reversed = graph.Reverse(TestContext.Current.CancellationToken);
        int[] toward = new int[graph.NodeCount];
        int[] queue = new int[graph.NodeCount];
        int visited = 0;
        return (RootIndex.RootsReaching(reversed, firstObject, target, toward, queue, ref visited, TestContext.Current.CancellationToken), toward);
    }

    // The objects from the root's first to the target, following the search's way back.
    private static int[] Chain(int[] toward, int root, int target)
    {
        List<int> chain = [];
        for (int node = toward[root] - 1; chain.Count < toward.Length; node = toward[node] - 1)
        {
            chain.Add(node);
            if (node == target)
            {
                return [.. chain];
            }
        }

        throw new InvalidOperationException($"The way back from root {root} does not reach the target.");
    }

    // Edges on a shortest way from the root to the target, by a forward search; 0 when there is none.
    private static int Distance(CompressedGraph graph, int root, int target)
    {
        Dictionary<int, int> distances = new() { [root] = 0 };
        Queue<int> pending = new([root]);
        while (pending.TryDequeue(out int node))
        {
            foreach (int next in graph.Successors(node))
            {
                if (distances.TryAdd(next, distances[node] + 1))
                {
                    if (next == target)
                    {
                        return distances[next];
                    }

                    pending.Enqueue(next);
                }
            }
        }

        return 0;
    }
}
