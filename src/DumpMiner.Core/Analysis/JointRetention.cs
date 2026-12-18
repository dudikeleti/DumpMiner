// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// What holders, such as collections, keep alive together, which a dominator tree cannot tell: an object that two
/// holders reference is dominated by neither. The graph is marked from node 0 without entering any holder or any
/// transient root, such as a thread's stack, so an unmarked node is reachable only through holders, or through a root
/// that holds it only for a while. A holder that a marked node references is an entry. An entry
/// shares the unmarked nodes it reaches without entering another entry with the other entries that reach some of
/// them the same way, its co-holders: every path from node 0 to those nodes ends through the entry or a co-holder, so
/// removing them all frees those nodes, and none of the co-holders can be left out.
/// </summary>
internal sealed class JointRetention
{
    private const int CancellationInterval = 1 << 16;

    private readonly CompressedGraph _graph;
    private readonly RetainedIndex _index;
    private readonly Func<int, long> _size;
    private readonly ulong[] _marked;
    private readonly ulong[] _entries;
    private readonly Dictionary<int, int> _referrers;
    private readonly int[] _keptEntries;
    private readonly NodeSet _reached;
    private readonly NodeSet _explored;
    private readonly List<int> _pending = [];

    private JointRetention(CompressedGraph graph, RetainedIndex index, Func<int, long> size, ulong[] marked, Dictionary<int, int> referrers)
    {
        _graph = graph;
        _index = index;
        _size = size;
        _marked = marked;
        _entries = new ulong[marked.Length];
        foreach (int entry in referrers.Keys)
        {
            Set(_entries, entry);
        }

        _referrers = referrers;
        _keptEntries = [.. referrers.Keys.Order()];
        _reached = new NodeSet(marked.Length);
        _explored = new NodeSet(marked.Length);
    }

    /// <summary>
    /// Marks <paramref name="graph"/> from node 0 without entering <paramref name="holders"/>, and without following
    /// node 0's references to <paramref name="transientRoots"/>, roots that hold what they reference only for a while,
    /// such as threads' stacks: what only they and holders lead to counts as kept alive by the holders. A stack holds an object while a method
    /// uses it, and a conservative scan of a stack also reads values left from earlier work, so one node of a linked
    /// list on a stack would otherwise keep the whole list out of what its holders keep alive. Dead ends of
    /// <paramref name="index"/> are not marked: each hangs from a single referrer and leads to no other node.
    /// </summary>
    public static JointRetention Compute(CompressedGraph graph, RetainedIndex index, Func<int, long> size, IEnumerable<int> holders, IEnumerable<int> transientRoots, CancellationToken cancellationToken)
    {
        int words = (graph.NodeCount + 63) >> 6;
        ulong[] blocked = new ulong[words];
        foreach (int holder in holders)
        {
            Set(blocked, holder);
        }

        ulong[] transient = new ulong[words];
        foreach (int root in transientRoots)
        {
            Set(transient, root);
        }

        ulong[] marked = new ulong[words];
        Dictionary<int, int> referrers = [];
        ReadOnlySpan<int> offsets = graph.Offsets;
        ReadOnlySpan<int> targets = graph.Targets;
        Stack<int> pending = new([0]);
        Set(marked, 0);
        long steps = 0;
        while (pending.TryPop(out int node))
        {
            if ((++steps & (CancellationInterval - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            foreach (int target in targets[offsets[node]..offsets[node + 1]])
            {
                if (Get(marked, target) || index.IsDeadEnd(target) || (node == 0 && Get(transient, target)))
                {
                    continue;
                }

                if (Get(blocked, target))
                {
                    referrers[target] = referrers.TryGetValue(target, out int other) ? Math.Min(other, node) : node;
                    continue;
                }

                Set(marked, target);
                pending.Push(target);
            }
        }

        return new JointRetention(graph, index, size, marked, referrers);
    }

    /// <summary>
    /// Of the marked nodes that reference <paramref name="entry"/>, the lowest: a root before any object, as the graph
    /// numbers them. -1 for a holder that is no entry.
    /// </summary>
    public int Referrer(int entry) => _referrers.GetValueOrDefault(entry, -1);

    /// <summary>
    /// The bytes that <paramref name="holder"/> keeps alive alone or with its co-holders, among the objects it reaches,
    /// and the co-holders. Null when that is less than <paramref name="minBytes"/>, and for a holder that is no entry:
    /// one reached only through other holders.
    /// </summary>
    public JointHolding? Measure(int holder, long minBytes, CancellationToken cancellationToken)
    {
        if (_index.IsDeadEnd(holder))
        {
            // Everything below a dead end has a single referrer: it keeps all of it alive alone.
            return _index.DeadEndBytes(holder) is var alone && alone >= minBytes ? new JointHolding(alone, []) : null;
        }

        if (!Get(_entries, holder))
        {
            return null;
        }

        try
        {
            long bytes = Reach(holder, cancellationToken);
            return bytes >= minBytes ? new JointHolding(bytes, CoHolders(holder, cancellationToken)) : null;
        }
        finally
        {
            _reached.Clear();
            _explored.Clear();
        }
    }

    // The unmarked nodes the holder reaches without entering another entry, in _reached, and their bytes with the dead
    // ends below them.
    private long Reach(int holder, CancellationToken cancellationToken)
    {
        ReadOnlySpan<int> offsets = _graph.Offsets;
        ReadOnlySpan<int> targets = _graph.Targets;
        long bytes = 0;
        long steps = 0;
        _pending.Clear();
        _pending.Add(holder);
        _reached.Add(holder);
        while (_pending.Count > 0)
        {
            if ((++steps & (CancellationInterval - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int node = _pending[^1];
            _pending.RemoveAt(_pending.Count - 1);
            bytes += _size(node);
            foreach (int target in targets[offsets[node]..offsets[node + 1]])
            {
                if (_reached.Contains(target) || Get(_marked, target))
                {
                    continue;
                }

                if (_index.IsDeadEnd(target))
                {
                    bytes += _index.DeadEndBytes(target);
                }
                else if (!Get(_entries, target))
                {
                    _reached.Add(target);
                    _pending.Add(target);
                }
            }
        }

        return bytes;
    }

    // The other entries that reach a node in _reached without entering another entry. What an entry explores without
    // reaching one leads to none, so later searches skip it.
    private List<int> CoHolders(int holder, CancellationToken cancellationToken)
    {
        ReadOnlySpan<int> offsets = _graph.Offsets;
        ReadOnlySpan<int> targets = _graph.Targets;
        List<int> coHolders = [];
        List<int> explored = [];
        long steps = 0;
        foreach (int entry in _keptEntries)
        {
            if (entry == holder)
            {
                continue;
            }

            bool shares = false;
            explored.Clear();
            _pending.Clear();
            _pending.Add(entry);
            while (!shares && _pending.Count > 0)
            {
                if ((++steps & (CancellationInterval - 1)) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int node = _pending[^1];
                _pending.RemoveAt(_pending.Count - 1);
                foreach (int target in targets[offsets[node]..offsets[node + 1]])
                {
                    if (_reached.Contains(target))
                    {
                        shares = true;
                        break;
                    }

                    if (!_explored.Contains(target) && !Get(_marked, target) && !_index.IsDeadEnd(target) && !Get(_entries, target))
                    {
                        _explored.Add(target);
                        explored.Add(target);
                        _pending.Add(target);
                    }
                }
            }

            if (shares)
            {
                coHolders.Add(entry);
                foreach (int node in explored)
                {
                    _explored.Remove(node);
                }
            }
        }

        return coHolders;
    }

    private static bool Get(ulong[] bits, int node) => (bits[node >> 6] & (1UL << (node & 63))) != 0;

    private static void Set(ulong[] bits, int node) => bits[node >> 6] |= 1UL << (node & 63);

    /// <summary>A set of nodes that clears in time proportional to what was added, until that is more than the set's words.</summary>
    private sealed class NodeSet(int words)
    {
        private readonly ulong[] _bits = new ulong[words];
        private readonly List<int> _added = [];
        private bool _overflow;

        public bool Contains(int node) => Get(_bits, node);

        public void Add(int node)
        {
            Set(_bits, node);
            if (_overflow)
            {
                return;
            }

            if (_added.Count < _bits.Length)
            {
                _added.Add(node);
            }
            else
            {
                _overflow = true;
                _added.Clear();
            }
        }

        public void Remove(int node) => _bits[node >> 6] &= ~(1UL << (node & 63));

        public void Clear()
        {
            if (_overflow)
            {
                Array.Clear(_bits);
            }
            else
            {
                foreach (int node in _added)
                {
                    Remove(node);
                }
            }

            _added.Clear();
            _overflow = false;
        }
    }
}

/// <param name="Bytes">What a holder keeps alive, alone or with its co-holders, among the objects it reaches.</param>
/// <param name="CoHolders">The other holders without which those objects stay alive; empty when the holder keeps them alone.</param>
internal sealed record JointHolding(long Bytes, IReadOnlyList<int> CoHolders);
