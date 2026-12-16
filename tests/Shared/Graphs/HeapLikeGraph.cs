// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Graphs;

/// <summary>Random graphs shaped like a heap, for tests that compare an algorithm with a simpler one.</summary>
public static class HeapLikeGraph
{
    /// <summary>
    /// A spanning tree from node 0, a few shared objects that many reference (types, back pointers), some cycles, and
    /// unreachable nodes.
    /// </summary>
    internal static CompressedGraph Create(Random random, int nodeCount)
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
