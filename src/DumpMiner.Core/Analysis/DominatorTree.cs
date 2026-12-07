// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Numerics;

namespace DumpMiner.Analysis;

/// <summary>
/// The immediate dominator of every node of a directed graph reachable from node 0: the last node that every path
/// from node 0 to it passes through. Computed with the Semi-NCA algorithm (Georgiadis, Tarjan and Werneck, "Finding
/// dominators in practice", 2006), in near-linear time. Nodes are numbered in depth-first preorder inside, so every
/// dominator comes before the nodes it dominates.
/// </summary>
internal sealed class DominatorTree
{
    /// <summary>The dominator of a node that is not reachable from node 0, and of node 0 itself.</summary>
    public const int None = -1;

    private const int CancellationInterval = 1 << 16;

    // Indexed by node.
    private readonly int[] _preorder;

    // Indexed by preorder number.
    private readonly int[] _nodes;
    private readonly int[] _dominators;

    private DominatorTree(int[] preorder, int[] nodes, int[] dominators, int reachable)
    {
        _preorder = preorder;
        _nodes = nodes;
        _dominators = dominators;
        ReachableCount = reachable;
    }

    /// <summary>Number of nodes of the graph.</summary>
    public int NodeCount => _preorder.Length;

    /// <summary>Number of nodes reachable from node 0, node 0 included.</summary>
    public int ReachableCount { get; }

    /// <summary>The reachable nodes in depth-first preorder: node 0 first, every node after its dominator.</summary>
    public ReadOnlySpan<int> Preorder => _nodes.AsSpan(0, ReachableCount);

    /// <summary>Whether the node can be reached from node 0.</summary>
    public bool IsReachable(int node) => _preorder[node] >= 0;

    /// <summary>The immediate dominator of a node; <see cref="None"/> for node 0 and for a node that is not reachable.</summary>
    public int Dominator(int node) => _preorder[node] is > 0 and var number ? _nodes[_dominators[number]] : None;

    /// <summary>
    /// For each reachable node, by its position in <see cref="Preorder"/>, the sum of <paramref name="weight"/> over the
    /// nodes it dominates, itself included. With object sizes as the weight, this is each object's retained size.
    /// </summary>
    public long[] SumOverDominated(Func<int, long> weight)
    {
        long[] sums = new long[ReachableCount];
        for (int number = 0; number < sums.Length; number++)
        {
            sums[number] = weight(_nodes[number]);
        }

        // Every node comes after its dominator in preorder, so going backwards each sum is complete before it is added.
        for (int number = sums.Length - 1; number > 0; number--)
        {
            sums[_dominators[number]] += sums[number];
        }

        return sums;
    }

    /// <summary>A node's position in <see cref="Preorder"/>; -1 for a node that is not reachable.</summary>
    public int Number(int node) => _preorder[node];

    /// <summary>Whether <paramref name="dominator"/> is on every path from node 0 to <paramref name="node"/>; a node dominates itself.</summary>
    public bool Dominates(int dominator, int node)
    {
        int target = _preorder[dominator];
        int current = _preorder[node];
        if (target < 0 || current < 0)
        {
            return false;
        }

        // A dominator has a lower preorder number than every node it dominates.
        while (current > target)
        {
            current = _dominators[current];
        }

        return current == target;
    }

    /// <summary>Computes the dominators of a graph given as compressed sparse rows.</summary>
    /// <param name="graph">The graph; node 0 is the start node.</param>
    /// <param name="cancellationToken">Stops the computation.</param>
    public static DominatorTree Compute(CompressedGraph graph, CancellationToken cancellationToken = default)
    {
        int nodeCount = graph.NodeCount;
        ReadOnlySpan<int> offsets = graph.Offsets;
        ReadOnlySpan<int> targets = graph.Targets;

        int[] preorder = new int[nodeCount];
        Array.Fill(preorder, -1);
        int[] nodes = new int[nodeCount];
        int[] parent = new int[nodeCount];

        // Scratch arrays of the search, reused below once it ends.
        int[] semi = new int[nodeCount];
        int[] label = new int[nodeCount];
        int reachable = Search(offsets, targets, preorder, nodes, parent, cursors: semi, stack: label, cancellationToken);

        (int[] predecessorOffsets, int[] predecessors) = Predecessors(offsets, targets, preorder, nodes, reachable);

        // Semidominators, from the last node in preorder to the second. Each processed node is linked to its parent
        // in a forest whose paths are compressed; label holds the smallest semidominator on the compressed path.
        int[] ancestor = new int[reachable];
        for (int number = 0; number < reachable; number++)
        {
            semi[number] = number;
            label[number] = number;
            ancestor[number] = -1;
        }

        int[] path = new int[64];
        for (int number = reachable - 1; number > 0; number--)
        {
            if ((number & (CancellationInterval - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int smallest = parent[number];
            for (int i = predecessorOffsets[number]; i < predecessorOffsets[number + 1]; i++)
            {
                int predecessor = predecessors[i];
                int candidate = predecessor <= number ? predecessor : Evaluate(predecessor, ancestor, label, ref path);
                if (candidate < smallest)
                {
                    smallest = candidate;
                }
            }

            semi[number] = smallest;
            label[number] = smallest;
            ancestor[number] = parent[number];
        }

        // The immediate dominator is the nearest common ancestor, in the dominator tree built so far, of the node's
        // semidominator and its parent: climb from the parent until a number no larger than the semidominator.
        int[] dominators = ancestor;
        dominators[0] = 0;
        for (int number = 1; number < reachable; number++)
        {
            int dominator = parent[number];
            while (dominator > semi[number])
            {
                dominator = dominators[dominator];
            }

            dominators[number] = dominator;
        }

        return new DominatorTree(preorder, nodes, dominators, reachable);
    }

    /// <summary>
    /// Iterative depth-first search from node 0. Fills <paramref name="preorder"/> (node to number),
    /// <paramref name="nodes"/> (number to node) and <paramref name="parent"/> (number to the parent's number), and
    /// returns how many nodes it reached.
    /// </summary>
    private static int Search(
        ReadOnlySpan<int> offsets,
        ReadOnlySpan<int> targets,
        int[] preorder,
        int[] nodes,
        int[] parent,
        int[] cursors,
        int[] stack,
        CancellationToken cancellationToken)
    {
        preorder[0] = 0;
        nodes[0] = 0;
        parent[0] = 0;
        cursors[0] = offsets[0];
        stack[0] = 0;
        int count = 1;
        int depth = 1;
        while (depth > 0)
        {
            int node = stack[depth - 1];
            int edge = cursors[node];
            if (edge == offsets[node + 1])
            {
                depth--;
                continue;
            }

            cursors[node] = edge + 1;
            int target = targets[edge];
            if (preorder[target] >= 0)
            {
                continue;
            }

            if ((count & (CancellationInterval - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            preorder[target] = count;
            nodes[count] = target;
            parent[count] = preorder[node];
            cursors[target] = offsets[target];
            stack[depth++] = target;
            count++;
        }

        return count;
    }

    /// <summary>The predecessors of each reachable node, by preorder number, as compressed sparse rows.</summary>
    private static (int[] Offsets, int[] Sources) Predecessors(ReadOnlySpan<int> offsets, ReadOnlySpan<int> targets, int[] preorder, int[] nodes, int reachable)
    {
        int[] counts = new int[reachable + 1];
        for (int number = 0; number < reachable; number++)
        {
            int node = nodes[number];
            foreach (int target in targets[offsets[node]..offsets[node + 1]])
            {
                counts[preorder[target] + 1]++;
            }
        }

        for (int number = 0; number < reachable; number++)
        {
            counts[number + 1] += counts[number];
        }

        int[] sources = new int[counts[reachable]];
        int[] next = counts[..reachable];
        for (int number = 0; number < reachable; number++)
        {
            int node = nodes[number];
            foreach (int target in targets[offsets[node]..offsets[node + 1]])
            {
                sources[next[preorder[target]]++] = number;
            }
        }

        return (counts, sources);
    }

    /// <summary>
    /// The smallest semidominator on the forest path from a processed node up to, not including, the root of its
    /// tree. Compresses the path so later calls are fast.
    /// </summary>
    private static int Evaluate(int number, int[] ancestor, int[] label, ref int[] path)
    {
        int depth = 0;
        int current = number;
        while (ancestor[ancestor[current]] >= 0)
        {
            if (depth == path.Length)
            {
                Array.Resize(ref path, depth * 2);
            }

            path[depth++] = current;
            current = ancestor[current];
        }

        // From the top of the path down, so each node's ancestor is already compressed.
        while (depth > 0)
        {
            int node = path[--depth];
            int up = ancestor[node];
            if (label[up] < label[node])
            {
                label[node] = label[up];
            }

            ancestor[node] = ancestor[up];
        }

        return label[number];
    }
}

/// <summary>
/// A directed graph as compressed sparse rows: the targets of node <c>n</c>'s edges are
/// <c>Targets[Offsets[n]..Offsets[n + 1]]</c>. Disposing it releases the storage it was given.
/// </summary>
internal sealed class CompressedGraph : IDisposable
{
    private readonly ReadOnlyMemory<int> _offsets;
    private readonly ReadOnlyMemory<int> _targets;
    private readonly IDisposable? _storage;

    public CompressedGraph(ReadOnlyMemory<int> offsets, ReadOnlyMemory<int> targets, IDisposable? storage = null)
    {
        if (offsets.Length == 0 || offsets.Span[0] != 0 || offsets.Span[^1] != targets.Length)
        {
            throw new ArgumentException("Offsets must start at 0 and end at the number of edges.", nameof(offsets));
        }

        _offsets = offsets;
        _targets = targets;
        _storage = storage;
    }

    public int NodeCount => _offsets.Length - 1;

    public int EdgeCount => _targets.Length;

    public ReadOnlySpan<int> Offsets => _offsets.Span;

    public ReadOnlySpan<int> Targets => _targets.Span;

    public ReadOnlySpan<int> Successors(int node)
    {
        ReadOnlySpan<int> offsets = Offsets;
        return Targets[offsets[node]..offsets[node + 1]];
    }

    /// <summary>Number of edges whose bit is set in <paramref name="removed"/>: bit <c>i</c> stands for edge <c>i</c> of <see cref="Targets"/>.</summary>
    public static int CountRemoved(ReadOnlySpan<ulong> removed)
    {
        int count = 0;
        foreach (ulong word in removed)
        {
            count += BitOperations.PopCount(word);
        }

        return count;
    }

    /// <summary>
    /// Copies the graph without the edges whose bit is set in <paramref name="removed"/> into
    /// <paramref name="offsets"/> (one more than the nodes) and <paramref name="targets"/> (the edges that are left).
    /// </summary>
    public void CopyWithout(ReadOnlySpan<ulong> removed, Span<int> offsets, Span<int> targets, CancellationToken cancellationToken)
    {
        ReadOnlySpan<int> sourceOffsets = Offsets;
        ReadOnlySpan<int> sourceTargets = Targets;
        int count = 0;
        for (int node = 0; node < NodeCount; node++)
        {
            if ((node & 0xFFFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            offsets[node] = count;
            for (int edge = sourceOffsets[node]; edge < sourceOffsets[node + 1]; edge++)
            {
                if ((removed[edge >> 6] & (1UL << (edge & 63))) == 0)
                {
                    targets[count++] = sourceTargets[edge];
                }
            }
        }

        offsets[NodeCount] = count;
    }

    /// <summary>
    /// The graph with every edge turned around: the targets of node <c>n</c> are the nodes with an edge to <c>n</c>, in
    /// node order, once per edge. Its arrays are memory-mapped when large, as <see cref="LargeArray{T}"/> decides.
    /// </summary>
    public CompressedGraph Reverse(CancellationToken cancellationToken)
    {
        LargeArray<int>? offsetStorage = null;
        LargeArray<int>? sourceStorage = null;
        try
        {
            offsetStorage = LargeArray<int>.Create(NodeCount + 1);
            sourceStorage = LargeArray<int>.Create(EdgeCount);
            Span<int> offsets = offsetStorage.Span;
            Span<int> sources = sourceStorage.Span;
            ReadOnlySpan<int> forwardOffsets = Offsets;
            ReadOnlySpan<int> targets = Targets;
            foreach (int target in targets)
            {
                offsets[target + 1]++;
            }

            for (int node = 0; node < NodeCount; node++)
            {
                offsets[node + 1] += offsets[node];
            }

            // Each node's offset serves as its write position, which leaves it at the next node's start.
            for (int node = 0; node < NodeCount; node++)
            {
                if ((node & 0xFFFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                for (int edge = forwardOffsets[node]; edge < forwardOffsets[node + 1]; edge++)
                {
                    sources[offsets[targets[edge]]++] = node;
                }
            }

            for (int node = NodeCount - 1; node > 0; node--)
            {
                offsets[node] = offsets[node - 1];
            }

            offsets[0] = 0;
            return new CompressedGraph(offsetStorage.Memory, sourceStorage.Memory, new ReferenceGraph.Storage(offsetStorage, sourceStorage));
        }
        catch
        {
            ((IDisposable?)offsetStorage)?.Dispose();
            ((IDisposable?)sourceStorage)?.Dispose();
            throw;
        }
    }

    /// <summary>Builds a graph from an edge list, keeping the order of each node's edges.</summary>
    public static CompressedGraph FromEdges(int nodeCount, IEnumerable<(int From, int To)> edges)
    {
        List<(int From, int To)> list = [.. edges];
        int[] offsets = new int[nodeCount + 1];
        foreach ((int from, _) in list)
        {
            offsets[from + 1]++;
        }

        for (int node = 0; node < nodeCount; node++)
        {
            offsets[node + 1] += offsets[node];
        }

        int[] targets = new int[list.Count];
        int[] next = offsets[..nodeCount];
        foreach ((int from, int to) in list)
        {
            targets[next[from]++] = to;
        }

        return new CompressedGraph(offsets, targets);
    }

    public void Dispose() => _storage?.Dispose();
}
