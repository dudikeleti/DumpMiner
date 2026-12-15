// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Numerics;

namespace DumpMiner.Analysis;

/// <summary>
/// The dominators and retained sizes of a graph whose nodes have sizes, computed on the part of the graph where they
/// are not obvious. Most objects of a heap have a single referrer and lead only to such objects: these dead ends form
/// trees, each hangs from its only referrer, which dominates it, and they dominate nothing outside their tree. They are
/// left out of the dominator computation, which runs on the remaining kept nodes, and their sizes are added to the
/// kept node they hang from. The result is the same as on the whole graph, for a fraction of the memory.
/// </summary>
internal sealed class RetainedIndex
{
    private const int CancellationInterval = 1 << 16;

    private readonly CompressedGraph _graph;
    private readonly Func<int, long> _size;
    private readonly ulong[] _dead;
    private readonly ulong[] _kept;
    private readonly int[] _keptRanks;
    private readonly int[] _keptNodes;
    private readonly long[] _retained;
    private (int[] Offsets, int[] Children)? _keptChildren;

    private RetainedIndex(CompressedGraph graph, Func<int, long> size, ulong[] dead, ulong[] kept, int[] keptRanks, int[] keptNodes, DominatorTree tree, long[] retained)
    {
        _graph = graph;
        _size = size;
        _dead = dead;
        _kept = kept;
        _keptRanks = keptRanks;
        _keptNodes = keptNodes;
        Tree = tree;
        _retained = retained;
    }

    /// <summary>The dominator tree of the kept nodes, numbered by <see cref="KeptNumber"/>.</summary>
    public DominatorTree Tree { get; }

    /// <summary>
    /// Number of kept nodes: node 0, the roots, and every reachable node that has several referrers or leads to one.
    /// The rest are dead ends.
    /// </summary>
    public int KeptCount => _keptNodes.Length;

    /// <summary>The retained size of node 0: the size of every reachable node.</summary>
    public long TotalBytes => _retained.Length > 0 ? _retained[0] : 0;

    /// <summary>Whether the node is reachable, has a single referrer and leads only to such nodes.</summary>
    public bool IsDeadEnd(int node) => Get(_dead, node);

    /// <summary>The number of a kept node in <see cref="Tree"/>; -1 for a dead end or an unreachable node.</summary>
    public int KeptNumber(int node) => Get(_kept, node) ? _keptRanks[node >> 6] + BitOperations.PopCount(_kept[node >> 6] & ((1UL << (node & 63)) - 1)) : -1;

    /// <summary>The node of a kept number.</summary>
    public int KeptNode(int number) => _keptNodes[number];

    /// <summary>
    /// The immediate dominator of a node; <see cref="DominatorTree.None"/> for node 0 and unreachable nodes. For a dead
    /// end it is the only referrer, found by a search through every edge.
    /// </summary>
    public int Dominator(int node)
    {
        if (KeptNumber(node) is >= 0 and var number)
        {
            return Tree.Dominator(number) is >= 0 and var dominator ? _keptNodes[dominator] : DominatorTree.None;
        }

        if (!IsDeadEnd(node))
        {
            return DominatorTree.None;
        }

        ReadOnlySpan<int> offsets = _graph.Offsets;
        int index = _graph.Targets.IndexOf(node);
        int referrer = offsets.BinarySearch(index);
        if (referrer < 0)
        {
            referrer = ~referrer - 1;
        }

        // Offsets repeat for nodes without edges: the referrer is the last node whose edges start at or before it.
        while (offsets[referrer + 1] <= index)
        {
            referrer++;
        }

        return referrer;
    }

    /// <summary>The bytes a node keeps alive by itself, its own size included; 0 for an unreachable node.</summary>
    public long Retained(int node) => KeptNumber(node) is >= 0 and var number
        ? _retained[Tree.Number(number)]
        : IsDeadEnd(node) ? DeadEndBytes(node) : 0;

    /// <summary>
    /// The nodes that <paramref name="node"/> references and dominates, once per reference: a node referenced by two
    /// of its fields comes twice. With the largest retained size among them, they show where its memory is.
    /// </summary>
    public IEnumerable<int> DominatedSuccessors(int node)
    {
        for (int edge = _graph.Offsets[node]; edge < _graph.Offsets[node + 1]; edge++)
        {
            // A dead end's only referrer dominates it.
            int successor = _graph.Targets[edge];
            if (IsDeadEnd(successor) || (KeptNumber(successor) >= 0 && Dominator(successor) == node))
            {
                yield return successor;
            }
        }
    }

    /// <summary>Calls <paramref name="visit"/> for <paramref name="node"/> and every node it dominates, once each.</summary>
    public void VisitDominated(int node, Action<int> visit)
    {
        ReadOnlySpan<int> offsets = _graph.Offsets;
        ReadOnlySpan<int> targets = _graph.Targets;
        (int[] childOffsets, int[] children) = _keptChildren ??= KeptChildren(Tree);
        Stack<int> kept = [];
        kept.Push(node);
        List<(int Next, int End)> path = [];
        while (kept.TryPop(out int top))
        {
            visit(top);
            if (KeptNumber(top) is >= 0 and var number)
            {
                foreach (int child in children.AsSpan(childOffsets[number], childOffsets[number + 1] - childOffsets[number]))
                {
                    kept.Push(_keptNodes[child]);
                }
            }

            // The dead ends below it: below a dead end there are only dead ends, each with a single referrer.
            path.Clear();
            path.Add((offsets[top], offsets[top + 1]));
            while (path.Count > 0)
            {
                int last = path.Count - 1;
                (int next, int end) = path[last];
                if (next == end)
                {
                    path.RemoveAt(last);
                    continue;
                }

                path[last] = (next + 1, end);
                int child = targets[next];
                if (IsDeadEnd(child))
                {
                    visit(child);
                    path.Add((offsets[child], offsets[child + 1]));
                }
            }
        }
    }

    // The children of each kept node in the dominator tree, by kept number.
    private static (int[] Offsets, int[] Children) KeptChildren(DominatorTree tree)
    {
        int[] offsets = new int[tree.NodeCount + 1];
        foreach (int number in tree.Preorder)
        {
            if (tree.Dominator(number) is >= 0 and var parent)
            {
                offsets[parent + 1]++;
            }
        }

        for (int i = 1; i < offsets.Length; i++)
        {
            offsets[i] += offsets[i - 1];
        }

        int[] children = new int[offsets[^1]];
        int[] next = offsets[..^1];
        foreach (int number in tree.Preorder)
        {
            if (tree.Dominator(number) is >= 0 and var parent)
            {
                children[next[parent]++] = number;
            }
        }

        return (offsets, children);
    }

    /// <summary>The total size of a dead end and the dead ends below it.</summary>
    public long DeadEndBytes(int node) => _graph.Offsets[node] == _graph.Offsets[node + 1]
        ? _size(node)
        : TreeBytes(_graph.Offsets, _graph.Targets, node, _size, []);

    // The total size of a tree of dead ends: below a dead end there are only dead ends, each with a single referrer,
    // so no node is seen twice. The search keeps one frame per level, so a huge array costs one frame, not one per
    // element.
    private static long TreeBytes(ReadOnlySpan<int> offsets, ReadOnlySpan<int> targets, int node, Func<int, long> size, List<(int Next, int End)> path)
    {
        long bytes = size(node);
        path.Clear();
        path.Add((offsets[node], offsets[node + 1]));
        while (path.Count > 0)
        {
            int top = path.Count - 1;
            (int next, int end) = path[top];
            if (next == end)
            {
                path.RemoveAt(top);
                continue;
            }

            path[top] = (next + 1, end);
            int child = targets[next];
            bytes += size(child);
            if (offsets[child] < offsets[child + 1])
            {
                path.Add((offsets[child], offsets[child + 1]));
            }
        }

        return bytes;
    }

    public static RetainedIndex Compute(CompressedGraph graph, Func<int, long> size, CancellationToken cancellationToken)
    {
        int nodeCount = graph.NodeCount;
        ReadOnlySpan<int> offsets = graph.Offsets;
        ReadOnlySpan<int> targets = graph.Targets;
        int words = (nodeCount + 63) >> 6;

        // Saturating count of referrers: once, or more than once.
        ulong[] once = new ulong[words];
        ulong[] more = new ulong[words];
        foreach (int target in targets)
        {
            ulong bit = 1UL << (target & 63);
            if ((once[target >> 6] & bit) != 0)
            {
                more[target >> 6] |= bit;
            }

            once[target >> 6] |= bit;
        }

        ulong[] dead = FindDeadEnds(offsets, targets, once, more, words, cancellationToken, out ulong[] reached);

        // Kept: reached and not a dead end.
        ulong[] kept = reached;
        int[] keptRanks = new int[words];
        int keptCount = 0;
        for (int word = 0; word < words; word++)
        {
            kept[word] &= ~dead[word];
            keptRanks[word] = keptCount;
            keptCount += BitOperations.PopCount(kept[word]);
        }

        int[] keptNodes = new int[keptCount];
        int[] reducedOffsets = new int[keptCount + 1];
        int edgeCount = 0;
        for (int word = 0, number = 0; word < words; word++)
        {
            for (ulong bits = kept[word]; bits != 0; bits &= bits - 1)
            {
                int node = (word << 6) + BitOperations.TrailingZeroCount(bits);
                keptNodes[number++] = node;
                foreach (int target in targets[offsets[node]..offsets[node + 1]])
                {
                    if (!Get(dead, target))
                    {
                        edgeCount++;
                    }
                }

                reducedOffsets[number] = edgeCount;
            }
        }

        int[] reducedTargets = new int[edgeCount];
        long[] deadBytes = new long[keptCount];
        List<(int Next, int End)> path = [];
        for (int number = 0, edge = 0; number < keptCount; number++)
        {
            if ((number & (CancellationInterval - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int node = keptNodes[number];
            foreach (int target in targets[offsets[node]..offsets[node + 1]])
            {
                if (!Get(dead, target))
                {
                    reducedTargets[edge++] = keptRanks[target >> 6] + BitOperations.PopCount(kept[target >> 6] & ((1UL << (target & 63)) - 1));
                    continue;
                }

                deadBytes[number] += TreeBytes(offsets, targets, target, size, path);
            }
        }

        var tree = DominatorTree.Compute(new CompressedGraph(reducedOffsets, reducedTargets), cancellationToken);
        long[] retained = tree.SumOverDominated(number => size(keptNodes[number]) + deadBytes[number]);
        return new RetainedIndex(graph, size, dead, kept, keptRanks, keptNodes, tree, retained);
    }

    // Depth-first search from node 0. A node is a dead end when it has a single referrer and every node it references
    // is a dead end, which is known when the node is left: a node still on the search path has a second referrer, the
    // edge that closes the cycle, so it is not one.
    private static ulong[] FindDeadEnds(ReadOnlySpan<int> offsets, ReadOnlySpan<int> targets, ulong[] once, ulong[] more, int words, CancellationToken cancellationToken, out ulong[] reached)
    {
        ulong[] dead = new ulong[words];
        reached = new ulong[words];
        if (offsets.Length <= 1)
        {
            return dead;
        }

        List<Frame> path = [new(0, offsets[0])];
        Set(reached, 0);
        long steps = 0;
        while (path.Count > 0)
        {
            if ((++steps & (CancellationInterval - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int top = path.Count - 1;
            Frame frame = path[top];
            if (frame.Edge < offsets[frame.Node + 1])
            {
                int target = targets[frame.Edge];
                path[top] = frame with { Edge = frame.Edge + 1 };
                if (!Get(reached, target))
                {
                    Set(reached, target);
                    path.Add(new Frame(target, offsets[target]));
                }
                else if (!Get(dead, target))
                {
                    path[top] = path[top] with { LeadsToShared = true };
                }

                continue;
            }

            path.RemoveAt(top);
            int node = frame.Node;
            if (node != 0 && !frame.LeadsToShared && Get(once, node) && !Get(more, node))
            {
                Set(dead, node);
            }
            else if (top > 0)
            {
                path[top - 1] = path[top - 1] with { LeadsToShared = true };
            }
        }

        return dead;
    }

    private static bool Get(ulong[] bits, int node) => (bits[node >> 6] & (1UL << (node & 63))) != 0;

    private static void Set(ulong[] bits, int node) => bits[node >> 6] |= 1UL << (node & 63);

    private readonly record struct Frame(int Node, int Edge, bool LeadsToShared = false);
}
