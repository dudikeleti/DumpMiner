// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// Counts objects by <see cref="ValueKey"/>. The groups are one array of values and an open-addressed table of their
/// numbers finds them, so that tens of millions of groups, as of a field that is different in every object, take little
/// more than their own bytes and can be paged out.
/// </summary>
internal sealed class GroupTable(bool totals) : IDisposable
{
    private const int InitialSlots = 1 << 10;

    // A slot holds the number of a group plus one, and above it 32 bits of its key's hash, which tell most other groups
    // apart and grow the table without a look at the groups. 0 is an empty slot.
    private LargeArray<ulong> _slots = LargeArray<ulong>.Create(InitialSlots);
    private readonly LargePages<Group> _groups = new();
    private readonly LargePages<ValueTotal>? _totals = totals ? new LargePages<ValueTotal>() : null;
    private LargeArray<Place>? _sorted;

    /// <summary>The groups there are, those <see cref="Sort"/> leaves out too.</summary>
    public int Count { get; private set; }

    /// <summary>Counts an object of <paramref name="bytes"/>, and adds <paramref name="value"/> to its group's total when it has one.</summary>
    public void Add(ValueKey key, ulong address, ulong bytes, HeapValue? value)
    {
        // Linear probing slows down as the table fills.
        if (Count >= _slots.Length / 4 * 3)
        {
            Grow();
        }

        int number = Find(key);
        if (number == Count)
        {
            _groups.Add(new Group(key, address));
            _totals?.Add(default);
            Count++;
        }

        ref Group group = ref _groups[number];
        group.Count++;
        group.Bytes += (long)bytes;
        if (value is { } added)
        {
            _totals![number].Add(added);
        }
    }

    /// <summary>A group and its total, by its place in the order <see cref="Sort"/> gave.</summary>
    public (Group Group, ValueTotal Total) this[int index]
    {
        get
        {
            int group = _sorted!.Span[index].Group;
            return (_groups[group], _totals?[group] ?? default);
        }
    }

    /// <summary>
    /// Orders the groups of at least <paramref name="minCount"/> objects by <paramref name="orderBy"/>, equal ones as
    /// they came, and returns how many they are. The table must not count after it.
    /// </summary>
    public int Sort(long minCount, string? orderBy, bool descending)
    {
        ((IDisposable)_slots).Dispose();
        _slots = LargeArray<ulong>.Create(0);
        int kept = 0;
        for (int i = 0; i < Count; i++)
        {
            kept += _groups[i].Count >= minCount ? 1 : 0;
        }

        _sorted = LargeArray<Place>.Create(kept);
        Span<Place> sorted = _sorted.Span;
        int next = 0;
        for (int i = 0; i < Count; i++)
        {
            ref readonly Group group = ref _groups[i];
            if (group.Count >= minCount)
            {
                ulong order = orderBy switch
                {
                    HeapQueryOrder.Bytes => (ulong)group.Bytes,
                    HeapQueryOrder.Sum => _totals![i].ToOrder(),
                    _ => (ulong)group.Count,
                };
                sorted[next++] = new Place(descending ? ~order : order, i);
            }
        }

        sorted.Sort();
        return kept;
    }

    public void Dispose()
    {
        ((IDisposable)_slots).Dispose();
        _groups.Dispose();
        _totals?.Dispose();
        ((IDisposable?)_sorted)?.Dispose();
    }

    // The number of the group with the key; when there is none, that of the next group, for which it takes a slot.
    private int Find(ValueKey key)
    {
        // Keys are often small numbers, so their bits are mixed.
        uint hash = (uint)((((ulong)key.Bits ^ (ulong)(key.Bits >> 64) ^ key.Tag) * 0x9E37_79B9_7F4A_7C15) >> 32);
        Span<ulong> slots = _slots.Span;
        int mask = slots.Length - 1;
        for (int at = (int)hash & mask; ; at = (at + 1) & mask)
        {
            ulong slot = slots[at];
            if (slot == 0)
            {
                slots[at] = ((ulong)hash << 32) | (uint)(Count + 1);
                return Count;
            }

            int number = (int)(uint)slot - 1;
            if ((uint)(slot >> 32) == hash && _groups[number].Key == key)
            {
                return number;
            }
        }
    }

    private void Grow()
    {
        if (_slots.Length > Array.MaxLength / 2)
        {
            throw new NotSupportedException($"The query makes more than {Count:N0} groups: group by a value that more objects share, or add a condition.");
        }

        LargeArray<ulong> larger = LargeArray<ulong>.Create(_slots.Length * 2);
        Span<ulong> slots = larger.Span;

        // The table's length is a power of two.
        int mask = slots.Length - 1;
        foreach (ulong slot in _slots.Span)
        {
            if (slot != 0)
            {
                int at = (int)(uint)(slot >> 32) & mask;
                while (slots[at] != 0)
                {
                    at = (at + 1) & mask;
                }

                slots[at] = slot;
            }
        }

        ((IDisposable)_slots).Dispose();
        _slots = larger;
    }

    /// <summary>The objects that share a key, in 48 bytes: a <see cref="UInt128"/> would align them to 64.</summary>
    /// <param name="key">What they share.</param>
    /// <param name="example">The first of them, from which its values are read again to show them.</param>
    internal struct Group(ValueKey key, ulong example)
    {
        private readonly ulong _low = (ulong)key.Bits;
        private readonly ulong _high = (ulong)(key.Bits >> 64);
        private readonly ulong _tag = key.Tag;

        public readonly ulong Example = example;
        public long Count;
        public long Bytes;

        public readonly ValueKey Key => new(new UInt128(_high, _low), _tag);
    }

    // Numbers to sort in place of the groups, which compare faster than a delegate that takes two groups.
    private readonly record struct Place(ulong Order, int Group) : IComparable<Place>
    {
        public int CompareTo(Place other) => Order != other.Order ? Order.CompareTo(other.Order) : Group.CompareTo(other.Group);
    }
}
