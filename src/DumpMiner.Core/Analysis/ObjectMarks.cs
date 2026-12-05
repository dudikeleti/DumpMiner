// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Two bits per possible object start in the GC heap: whether a reference reached the object, and whether a second
/// one did. Bits are allocated per segment on first use: about a sixty-fourth of the heap's size in a 64-bit process,
/// a thirty-second in a 32-bit one.
/// </summary>
internal sealed class ObjectMarks
{
    private readonly MemoryRange[] _segments;
    private readonly ulong[]?[] _reached;
    private readonly ulong[]?[] _shared;
    private readonly int _shift;
    private int _lastSegment;

    /// <param name="segments">Address ranges that can hold objects; they must not overlap.</param>
    /// <param name="pointerSize">8 for a 64-bit process, 4 for a 32-bit one.</param>
    public ObjectMarks(IEnumerable<MemoryRange> segments, int pointerSize)
    {
        _segments = [.. segments.Where(static s => s.Length > 0).OrderBy(static s => s.Start)];
        _reached = new ulong[]?[_segments.Length];
        _shared = new ulong[]?[_segments.Length];

        // The smallest object is three pointers, so two objects never start in the same 16-byte (8-byte) slot.
        _shift = pointerSize == 8 ? 4 : 3;
    }

    /// <summary>Bytes allocated for the bits so far.</summary>
    public long AllocatedBytes => (_reached.Sum(static b => (long?)b?.Length ?? 0) + _shared.Sum(static b => (long?)b?.Length ?? 0)) * sizeof(ulong);

    /// <summary>Records a reference to <paramref name="address"/>. A second reference marks the object as shared.</summary>
    public Reach AddReference(ulong address)
    {
        if (!TryLocate(address, out int segment, out ulong slot))
        {
            return Reach.OutsideHeap;
        }

        if (!Set(ref _reached[segment], segment, slot))
        {
            return Reach.First;
        }

        Set(ref _shared[segment], segment, slot);
        return Reach.Again;
    }

    /// <summary>Marks an object that was already reached as shared; an address no reference reached is ignored.</summary>
    public void AddReferrer(ulong address)
    {
        if (TryLocate(address, out int segment, out ulong slot) && Get(_reached[segment], slot))
        {
            Set(ref _shared[segment], segment, slot);
        }
    }

    public bool InHeap(ulong address) => TryLocate(address, out _, out _);

    public bool IsReached(ulong address) => TryLocate(address, out int segment, out ulong slot) && Get(_reached[segment], slot);

    /// <summary>Reached by exactly one reference.</summary>
    public bool IsSingle(ulong address) => TryLocate(address, out int segment, out ulong slot) && Get(_reached[segment], slot) && !Get(_shared[segment], slot);

    public bool IsShared(ulong address) => TryLocate(address, out int segment, out ulong slot) && Get(_shared[segment], slot);

    private bool TryLocate(ulong address, out int segment, out ulong slot)
    {
        segment = _lastSegment;
        if (segment >= _segments.Length || !_segments[segment].Contains(address))
        {
            segment = Find(address);
            if (segment < 0)
            {
                slot = 0;
                return false;
            }

            _lastSegment = segment;
        }

        slot = (address - _segments[segment].Start) >> _shift;
        return true;
    }

    private int Find(ulong address)
    {
        int low = 0;
        int high = _segments.Length - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            MemoryRange range = _segments[middle];
            if (address < range.Start)
            {
                high = middle - 1;
            }
            else if (address >= range.End)
            {
                low = middle + 1;
            }
            else
            {
                return middle;
            }
        }

        return -1;
    }

    private static bool Get(ulong[]? bits, ulong slot) => bits is not null && (bits[slot >> 6] & (1UL << (int)(slot & 63))) != 0;

    // Sets the bit and returns whether it was already set.
    private bool Set(ref ulong[]? bits, int segment, ulong slot)
    {
        bits ??= new ulong[(int)((((_segments[segment].Length - 1) >> _shift) >> 6) + 1)];
        ref ulong word = ref bits[slot >> 6];
        ulong bit = 1UL << (int)(slot & 63);
        bool wasSet = (word & bit) != 0;
        word |= bit;
        return wasSet;
    }
}

/// <summary>What recording a reference found.</summary>
internal enum Reach
{
    /// <summary>The address is not in the GC heap.</summary>
    OutsideHeap,

    /// <summary>The first reference to the object.</summary>
    First,

    /// <summary>The object was reached before.</summary>
    Again,
}
