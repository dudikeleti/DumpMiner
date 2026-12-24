// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>A set of graph nodes that clears in time proportional to what was added, until that is more than the set's words.</summary>
/// <param name="words">The number of 64-bit words that hold one bit for each node.</param>
internal sealed class NodeSet(int words)
{
    private readonly ulong[] _bits = new ulong[words];
    private readonly List<int> _added = [];
    private bool _overflow;

    public bool Contains(int node) => (_bits[node >> 6] & (1UL << (node & 63))) != 0;

    public void Add(int node)
    {
        _bits[node >> 6] |= 1UL << (node & 63);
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
