// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// Counts objects by <see cref="ValueKey"/>. An open-addressed table in one array of values, so that tens of millions of
/// groups, as of a field that is different in every object, can be paged out instead of taking the process's memory.
/// </summary>
internal sealed class GroupTable(bool totals) : IDisposable
{
    private const int InitialSize = 1 << 10;

    private LargeArray<Group> _groups = LargeArray<Group>.Create(InitialSize);
    private readonly LargeList<ValueTotal>? _totals = totals ? new LargeList<ValueTotal>() : null;

    public int Count { get; private set; }

    /// <summary>Counts an object of <paramref name="bytes"/>, and adds <paramref name="number"/> to its group's total when it has one.</summary>
    public void Add(ValueKey key, ulong address, ulong bytes, HeapValue? number)
    {
        // Linear probing slows down as the table fills.
        if (Count >= _groups.Length / 4 * 3)
        {
            Grow();
        }

        ref Group group = ref Find(_groups.Span, key);
        if (group.Count == 0)
        {
            group = new Group { Key = key, Example = address, Total = Count++ };
            _totals?.Add(default);
        }

        group.Count++;
        group.Bytes += (long)bytes;
        group.Example = Math.Min(group.Example, address);
        if (number is { } added)
        {
            _totals!.Span[group.Total].Add(added);
        }
    }

    public ValueTotal TotalOf(Group group) => _totals?[group.Total] ?? default;

    /// <summary>A group, by its place in <see cref="Sorted"/>.</summary>
    public Group this[int index] => _groups.Span[index];

    /// <summary>
    /// The groups of at least <paramref name="minCount"/> objects in the order of <paramref name="orderBy"/>, equal ones
    /// by address. The table must not count after it.
    /// </summary>
    public Span<Group> Sorted(long minCount, string? orderBy, bool descending)
    {
        Span<Group> groups = _groups.Span;
        int kept = 0;
        for (int i = 0; i < groups.Length; i++)
        {
            if (groups[i].Count >= minCount)
            {
                groups[kept++] = groups[i];
            }
        }

        Comparison<Group> compare = orderBy switch
        {
            HeapQueryOrder.Bytes => static (a, b) => a.Bytes.CompareTo(b.Bytes),
            HeapQueryOrder.Sum => (a, b) => TotalOf(a).ToDouble().CompareTo(TotalOf(b).ToDouble()),
            _ => static (a, b) => a.Count.CompareTo(b.Count),
        };
        Span<Group> listed = groups[..kept];
        listed.Sort((a, b) => compare(a, b) is not 0 and var order ? (descending ? -order : order) : a.Example.CompareTo(b.Example));
        return listed;
    }

    public void Dispose()
    {
        ((IDisposable)_groups).Dispose();
        _totals?.Dispose();
    }

    private static ref Group Find(Span<Group> groups, ValueKey key)
    {
        // The table's length is a power of two. Keys are often small numbers, so their bits are mixed.
        int mask = groups.Length - 1;
        ulong hash = ((ulong)key.Bits ^ (ulong)(key.Bits >> 64) ^ key.Tag) * 0x9E37_79B9_7F4A_7C15;
        int slot = (int)(hash >> 32) & mask;
        while (groups[slot].Count != 0 && groups[slot].Key != key)
        {
            slot = (slot + 1) & mask;
        }

        return ref groups[slot];
    }

    private void Grow()
    {
        if (_groups.Length > Array.MaxLength / 2)
        {
            throw new NotSupportedException($"The query makes more than {Count:N0} groups: group by a value that more objects share, or add a condition.");
        }

        LargeArray<Group> larger = LargeArray<Group>.Create(_groups.Length * 2);
        Span<Group> groups = larger.Span;
        foreach (ref readonly Group group in _groups.Span)
        {
            if (group.Count != 0)
            {
                Find(groups, group.Key) = group;
            }
        }

        ((IDisposable)_groups).Dispose();
        _groups = larger;
    }

    /// <summary>The objects that share a key.</summary>
    internal struct Group
    {
        public ValueKey Key;
        public long Count;
        public long Bytes;

        /// <summary>The lowest address of its objects, from which its values are read again to show them.</summary>
        public ulong Example;

        public int Total;
    }
}
