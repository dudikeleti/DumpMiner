// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Graphs;

/// <summary>
/// An independent check of <see cref="DominatorTree"/>: the iterative data-flow algorithm of Cooper, Harvey and
/// Kennedy ("A simple, fast dominance algorithm", 2001). It shares no code with the engine and can be quadratic, so it
/// is only for tests.
/// </summary>
public static class IterativeDominators
{
    /// <summary>The immediate dominator of each node, or <see cref="DominatorTree.None"/> for node 0 and unreachable nodes.</summary>
    internal static int[] Compute(CompressedGraph graph)
    {
        int count = graph.NodeCount;
        int[] postorder = new int[count];
        Array.Fill(postorder, -1);
        List<int> order = [];

        // Postorder with an explicit stack of (node, next edge).
        bool[] seen = new bool[count];
        var stack = new Stack<(int Node, int Edge)>();
        stack.Push((0, 0));
        seen[0] = true;
        while (stack.TryPop(out var frame))
        {
            ReadOnlySpan<int> successors = graph.Successors(frame.Node);
            int edge = frame.Edge;
            while (edge < successors.Length && seen[successors[edge]])
            {
                edge++;
            }

            if (edge == successors.Length)
            {
                postorder[frame.Node] = order.Count;
                order.Add(frame.Node);
                continue;
            }

            stack.Push((frame.Node, edge + 1));
            seen[successors[edge]] = true;
            stack.Push((successors[edge], 0));
        }

        var predecessors = new List<int>[count];
        for (int node = 0; node < count; node++)
        {
            predecessors[node] = [];
        }

        for (int node = 0; node < count; node++)
        {
            if (seen[node])
            {
                foreach (int target in graph.Successors(node))
                {
                    predecessors[target].Add(node);
                }
            }
        }

        int[] dominators = new int[count];
        Array.Fill(dominators, -1);
        dominators[0] = 0;
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = order.Count - 1; i >= 0; i--)
            {
                int node = order[i];
                if (node == 0)
                {
                    continue;
                }

                int candidate = -1;
                foreach (int predecessor in predecessors[node])
                {
                    if (dominators[predecessor] < 0)
                    {
                        continue;
                    }

                    candidate = candidate < 0 ? predecessor : Intersect(predecessor, candidate);
                }

                if (dominators[node] != candidate)
                {
                    dominators[node] = candidate;
                    changed = true;
                }
            }
        }

        dominators[0] = DominatorTree.None;
        return dominators;

        int Intersect(int a, int b)
        {
            while (a != b)
            {
                while (postorder[a] < postorder[b])
                {
                    a = dominators[a];
                }

                while (postorder[b] < postorder[a])
                {
                    b = dominators[b];
                }
            }

            return a;
        }
    }
}
