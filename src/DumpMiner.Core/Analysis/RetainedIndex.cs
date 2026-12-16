// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Numerics;

namespace DumpMiner.Analysis;

/// <summary>
/// The dominators and retained sizes of a graph whose nodes have sizes, computed on the part of the graph where they
/// are not obvious. Most objects of a heap have a single referrer and lead only to such objects: these dead ends form
/// trees, each hangs from its only referrer, which dominates it, and they dominate nothing outside their tree. They are
/// left out of the dominator computation, which runs on the remaining kept nodes, and their sizes are added to the
/// kept node they hang from. The result is the same as on the whole graph, for a fraction of the memory. Its arrays are
/// memory-mapped when large (<see cref="LargeArray{T}"/>), so a heap of shared structures, such as a cache with an index
/// and a recency list, can be paged out; dispose it to release them.
/// </summary>
internal sealed class RetainedIndex : IDisposable
{
    private const int CancellationInterval = 1 << 16;

    private readonly CompressedGraph _graph;
    private readonly Func<int, long> _size;
    private readonly LargeArray<ulong> _dead;
    private readonly LargeArray<ulong> _kept;
    private readonly LargeArray<int> _keptRanks;
    private readonly LargeArray<int> _keptNodes;
    private readonly LargeArray<long> _retained;
    private CompressedGraph? _keptChildren;

    private RetainedIndex(CompressedGraph graph, Func<int, long> size, LargeArray<ulong> dead, LargeArray<ulong> kept, LargeArray<int> keptRanks, LargeArray<int> keptNodes, DominatorTree tree, LargeArray<long> retained)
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
    public long TotalBytes => _retained.Length > 0 ? _retained.Span[0] : 0;

    /// <summary>Whether the node is reachable, has a single referrer and leads only to such nodes.</summary>
    public bool IsDeadEnd(int node) => Get(_dead.Span, node);

    /// <summary>The number of a kept node in <see cref="Tree"/>; -1 for a dead end or an unreachable node.</summary>
    public int KeptNumber(int node) => NumberOfKept(_kept.Span, _keptRanks.Span, node);

    /// <summary>The node of a kept number.</summary>
    public int KeptNode(int number) => _keptNodes.Span[number];

    /// <summary>
    /// The immediate dominator of a node; <see cref="DominatorTree.None"/> for node 0 and unreachable nodes. For a dead
    /// end it is the only referrer, found by a search through every edge.
    /// </summary>
    public int Dominator(int node)
    {
        if (KeptNumber(node) is >= 0 and var number)
        {
            return Tree.Dominator(number) is >= 0 and var dominator ? _keptNodes.Span[dominator] : DominatorTree.None;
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
        ? _retained.Span[Tree.Number(number)]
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
        CompressedGraph children = _keptChildren ??= KeptChildren(Tree);
        Stack<int> kept = [];
        kept.Push(node);
        using var path = new LargeList<Frame>();
        while (kept.TryPop(out int top))
        {
            visit(top);
            if (KeptNumber(top) is >= 0 and var number)
            {
                foreach (int child in children.Successors(number))
                {
                    kept.Push(_keptNodes.Span[child]);
                }
            }

            // The dead ends below it: below a dead end there are only dead ends, each with a single referrer.
            ReadOnlySpan<int> offsets = _graph.Offsets;
            ReadOnlySpan<int> targets = _graph.Targets;
            path.Clear();
            path.Add(new Frame(offsets[top], offsets[top + 1]));
            while (path.Count > 0)
            {
                ref Frame frame = ref path[path.Count - 1];
                if (frame.Next == frame.End)
                {
                    path.RemoveLast();
                    continue;
                }

                int child = targets[frame.Next++];
                if (IsDeadEnd(child))
                {
                    visit(child);
                    path.Add(new Frame(offsets[child], offsets[child + 1]));
                }
            }
        }
    }

    public void Dispose()
    {
        _keptChildren?.Dispose();
        Tree.Dispose();
        foreach (IDisposable array in (IDisposable[])[_dead, _kept, _keptRanks, _keptNodes, _retained])
        {
            array.Dispose();
        }
    }

    // The children of each kept node in the dominator tree, by kept number.
    private static CompressedGraph KeptChildren(DominatorTree tree)
    {
        LargeArray<int>? offsetStorage = null;
        LargeArray<int>? childStorage = null;
        try
        {
            offsetStorage = LargeArray<int>.Create(tree.NodeCount + 1);
            Span<int> offsets = offsetStorage.Span;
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

            // Each parent's offset serves as its write position, which leaves it at the next parent's start.
            childStorage = LargeArray<int>.Create(offsets[^1]);
            Span<int> children = childStorage.Span;
            foreach (int number in tree.Preorder)
            {
                if (tree.Dominator(number) is >= 0 and var parent)
                {
                    children[offsets[parent]++] = number;
                }
            }

            for (int i = offsets.Length - 1; i > 0; i--)
            {
                offsets[i] = offsets[i - 1];
            }

            offsets[0] = 0;
            var graph = new CompressedGraph(offsetStorage.Memory, childStorage.Memory, new ReferenceGraph.Storage(offsetStorage, childStorage));
            (offsetStorage, childStorage) = (null, null);
            return graph;
        }
        finally
        {
            ((IDisposable?)offsetStorage)?.Dispose();
            ((IDisposable?)childStorage)?.Dispose();
        }
    }

    /// <summary>The total size of a dead end and the dead ends below it.</summary>
    public long DeadEndBytes(int node)
    {
        if (_graph.Offsets[node] == _graph.Offsets[node + 1])
            return _size(node);

        using var path = new LargeList<Frame>();
        return TreeBytes(_graph.Offsets, _graph.Targets, node, _size, path);
    }

    // The total size of a tree of dead ends: below a dead end there are only dead ends, each with a single referrer,
    // so no node is seen twice. The search keeps one frame per level, so a huge array costs one frame, not one per
    // element.
    private static long TreeBytes(ReadOnlySpan<int> offsets, ReadOnlySpan<int> targets, int node, Func<int, long> size, LargeList<Frame> path)
    {
        long bytes = size(node);
        path.Clear();
        path.Add(new Frame(offsets[node], offsets[node + 1]));
        while (path.Count > 0)
        {
            ref Frame frame = ref path[path.Count - 1];
            if (frame.Next == frame.End)
            {
                path.RemoveLast();
                continue;
            }

            int child = targets[frame.Next++];
            bytes += size(child);
            if (offsets[child] < offsets[child + 1])
            {
                path.Add(new Frame(offsets[child], offsets[child + 1]));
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

        // Each array is released as soon as the computation no longer needs it; those the index keeps on failure.
        LargeArray<ulong>? once = null, more = null, dead = null, kept = null;
        LargeArray<int>? keptRanks = null, keptNodes = null, reducedOffsets = null, reducedTargets = null;
        LargeArray<long>? deadBytes = null, retained = null;
        DominatorTree? tree = null;
        try
        {
            // Saturating count of referrers: once, or more than once.
            once = LargeArray<ulong>.Create(words);
            more = LargeArray<ulong>.Create(words);
            Span<ulong> onceBits = once.Span;
            Span<ulong> moreBits = more.Span;
            foreach (int target in targets)
            {
                ulong bit = 1UL << (target & 63);
                if ((onceBits[target >> 6] & bit) != 0)
                {
                    moreBits[target >> 6] |= bit;
                }

                onceBits[target >> 6] |= bit;
            }

            dead = LargeArray<ulong>.Create(words);
            kept = LargeArray<ulong>.Create(words);
            FindDeadEnds(offsets, targets, onceBits, moreBits, dead.Span, reached: kept.Span, cancellationToken);
            ((IDisposable)once).Dispose();
            ((IDisposable)more).Dispose();
            (once, more) = (null, null);

            // Kept: reached and not a dead end.
            Span<ulong> deadBits = dead.Span;
            Span<ulong> keptBits = kept.Span;
            keptRanks = LargeArray<int>.Create(words);
            Span<int> ranks = keptRanks.Span;
            int keptCount = 0;
            for (int word = 0; word < words; word++)
            {
                keptBits[word] &= ~deadBits[word];
                ranks[word] = keptCount;
                keptCount += BitOperations.PopCount(keptBits[word]);
            }

            keptNodes = LargeArray<int>.Create(keptCount);
            reducedOffsets = LargeArray<int>.Create(keptCount + 1);
            Span<int> keptNodeSpan = keptNodes.Span;
            Span<int> reducedOffsetSpan = reducedOffsets.Span;
            int edgeCount = 0;
            for (int word = 0, number = 0; word < words; word++)
            {
                for (ulong bits = keptBits[word]; bits != 0; bits &= bits - 1)
                {
                    int node = (word << 6) + BitOperations.TrailingZeroCount(bits);
                    keptNodeSpan[number++] = node;
                    foreach (int target in targets[offsets[node]..offsets[node + 1]])
                    {
                        if (!Get(deadBits, target))
                        {
                            edgeCount++;
                        }
                    }

                    reducedOffsetSpan[number] = edgeCount;
                }
            }

            reducedTargets = LargeArray<int>.Create(edgeCount);
            deadBytes = LargeArray<long>.Create(keptCount);
            Span<int> reducedTargetSpan = reducedTargets.Span;
            Span<long> deadByteSpan = deadBytes.Span;
            using (var path = new LargeList<Frame>())
            {
                for (int number = 0, edge = 0; number < keptCount; number++)
                {
                    if ((number & (CancellationInterval - 1)) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    int node = keptNodeSpan[number];
                    foreach (int target in targets[offsets[node]..offsets[node + 1]])
                    {
                        if (!Get(deadBits, target))
                        {
                            reducedTargetSpan[edge++] = NumberOfKept(keptBits, ranks, target);
                            continue;
                        }

                        deadByteSpan[number] += TreeBytes(offsets, targets, target, size, path);
                    }
                }
            }

            using (var reduced = new CompressedGraph(reducedOffsets.Memory, reducedTargets.Memory, new ReferenceGraph.Storage(reducedOffsets, reducedTargets)))
            {
                (reducedOffsets, reducedTargets) = (null, null);
                tree = DominatorTree.Compute(reduced, cancellationToken);
            }

            LargeArray<int> keptNodeArray = keptNodes;
            LargeArray<long> deadByteArray = deadBytes;
            retained = tree.SumOverDominated(number => size(keptNodeArray.Span[number]) + deadByteArray.Span[number]);
            ((IDisposable)deadBytes).Dispose();
            deadBytes = null;

            var index = new RetainedIndex(graph, size, dead, kept, keptRanks, keptNodes, tree, retained);
            (dead, kept, keptRanks, keptNodes, tree, retained) = (null, null, null, null, null, null);
            return index;
        }
        finally
        {
            tree?.Dispose();
            foreach (IDisposable? array in (IDisposable?[])[once, more, dead, kept, keptRanks, keptNodes, reducedOffsets, reducedTargets, deadBytes, retained])
            {
                array?.Dispose();
            }
        }
    }

    // The number of a kept node: the kept nodes before its word, then those before it in its word.
    private static int NumberOfKept(ReadOnlySpan<ulong> kept, ReadOnlySpan<int> ranks, int node) =>
        Get(kept, node) ? ranks[node >> 6] + BitOperations.PopCount(kept[node >> 6] & ((1UL << (node & 63)) - 1)) : -1;

    // Depth-first search from node 0. A node is a dead end when it has a single referrer and every node it references
    // is a dead end, which is known when the node is left: a node still on the search path has a second referrer, the
    // edge that closes the cycle, so it is not one.
    private static void FindDeadEnds(ReadOnlySpan<int> offsets, ReadOnlySpan<int> targets, ReadOnlySpan<ulong> once, ReadOnlySpan<ulong> more, Span<ulong> dead, Span<ulong> reached, CancellationToken cancellationToken)
    {
        if (offsets.Length <= 1)
        {
            return;
        }

        // A linked list of millions of objects is a path of millions of frames.
        using var path = new LargeList<SearchFrame>();
        path.Add(new SearchFrame(0, offsets[0]));
        Set(reached, 0);
        long steps = 0;
        while (path.Count > 0)
        {
            if ((++steps & (CancellationInterval - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int top = path.Count - 1;
            ref SearchFrame frame = ref path[top];
            if (frame.Edge < offsets[frame.Node + 1])
            {
                int target = targets[frame.Edge++];
                if (!Get(reached, target))
                {
                    Set(reached, target);
                    path.Add(new SearchFrame(target, offsets[target]));
                }
                else if (!Get(dead, target))
                {
                    frame.LeadsToShared = true;
                }

                continue;
            }

            int node = frame.Node;
            bool leadsToShared = frame.LeadsToShared;
            path.RemoveLast();
            if (node != 0 && !leadsToShared && Get(once, node) && !Get(more, node))
            {
                Set(dead, node);
            }
            else if (top > 0)
            {
                path[top - 1].LeadsToShared = true;
            }
        }
    }

    private static bool Get(ReadOnlySpan<ulong> bits, int node) => (bits[node >> 6] & (1UL << (node & 63))) != 0;

    private static void Set(Span<ulong> bits, int node) => bits[node >> 6] |= 1UL << (node & 63);

    private record struct Frame(int Next, int End);

    private record struct SearchFrame(int Node, int Edge, bool LeadsToShared = false);
}
