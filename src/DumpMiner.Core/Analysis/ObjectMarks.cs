// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Three bits per possible object start in the GC heap: whether a reference reached the object, whether a second one
/// did, and which half of its slot the object starts in, so its address can be found again. Bits are allocated per
/// segment on first use: about a forty-third of the heap's size in a 64-bit process, a twenty-first in a 32-bit one.
/// </summary>
internal sealed class ObjectMarks
{
    private readonly MemoryRange[] _segments;
    private readonly ulong[]?[] _reached;
    private readonly ulong[]?[] _shared;
    private readonly ulong[]?[] _secondHalf;
    private readonly int _shift;
    private int _lastSegment;

    // The index: reached objects before each segment, and before each 64-slot word of a segment.
    private int[]? _segmentRanks;
    private int[]?[]? _wordRanks;

    /// <param name="segments">Address ranges that can hold objects; they must not overlap.</param>
    /// <param name="pointerSize">8 for a 64-bit process, 4 for a 32-bit one.</param>
    public ObjectMarks(IEnumerable<MemoryRange> segments, int pointerSize)
    {
        _segments = [.. segments.Where(static s => s.Length > 0).OrderBy(static s => s.Start)];
        _reached = new ulong[]?[_segments.Length];
        _shared = new ulong[]?[_segments.Length];
        _secondHalf = new ulong[]?[_segments.Length];

        // The smallest object is three pointers, so two objects never start in the same 16-byte (8-byte) slot.
        _shift = pointerSize == 8 ? 4 : 3;
    }

    /// <summary>Bytes allocated for the bits so far.</summary>
    public long AllocatedBytes => new[] { _reached, _shared, _secondHalf }.Sum(static bits => bits.Sum(static b => (long?)b?.Length ?? 0)) * sizeof(ulong);

    /// <summary>Records a reference to <paramref name="address"/>. A second reference marks the object as shared.</summary>
    public Reach AddReference(ulong address)
    {
        if (!TryLocate(address, out int segment, out ulong slot))
        {
            return Reach.OutsideHeap;
        }

        if (!Set(ref _reached[segment], segment, slot))
        {
            // Objects are pointer-aligned and a slot is two pointers wide.
            if (((address - _segments[segment].Start) & HalfSlot) != 0)
            {
                Set(ref _secondHalf[segment], segment, slot);
            }

            return Reach.First;
        }

        Set(ref _shared[segment], segment, slot);
        return Reach.Again;
    }

    /// <summary>
    /// Marks an object that was already reached as shared; an address no reference reached is ignored, also one inside
    /// a reached object.
    /// </summary>
    public void AddReferrer(ulong address)
    {
        if (TryLocateReached(address, out int segment, out ulong slot))
        {
            Set(ref _shared[segment], segment, slot);
        }
    }

    private ulong HalfSlot => 1UL << (_shift - 1);

    public bool InHeap(ulong address) => TryLocate(address, out _, out _);

    /// <summary>Whether <paramref name="address"/> is where a reached object starts; false for an address inside one.</summary>
    public bool IsReached(ulong address) => TryLocateReached(address, out _, out _);

    /// <summary>Reached by exactly one reference.</summary>
    public bool IsSingle(ulong address) => TryLocateReached(address, out int segment, out ulong slot) && !Get(_shared[segment], slot);

    public bool IsShared(ulong address) => TryLocateReached(address, out int segment, out ulong slot) && Get(_shared[segment], slot);

    /// <summary>Number of reached objects; known once <see cref="BuildIndex"/> has run.</summary>
    public int ReachedCount { get; private set; }

    /// <summary>
    /// Numbers the reached objects from 0 in address order, for <see cref="IndexOf"/> and <see cref="AddressOf"/>.
    /// Marking must be over: a reference added afterwards is not numbered. Costs one int per 64 slots of the heap, a
    /// 256th of its size on 64-bit and a 128th on 32-bit, once: a second call keeps the index.
    /// </summary>
    public void BuildIndex()
    {
        if (_segmentRanks is not null)
        {
            return;
        }

        _segmentRanks = new int[_segments.Length + 1];
        _wordRanks = new int[]?[_segments.Length];
        long count = 0;
        for (int segment = 0; segment < _segments.Length; segment++)
        {
            _segmentRanks[segment] = checked((int)count);
            if (_reached[segment] is not { } bits)
            {
                continue;
            }

            int[] ranks = new int[bits.Length];
            int inSegment = 0;
            for (int word = 0; word < bits.Length; word++)
            {
                ranks[word] = inSegment;
                inSegment += BitOperations.PopCount(bits[word]);
            }

            _wordRanks[segment] = ranks;
            count += inSegment;
        }

        // More objects than an index can number would need a heap of tens of gigabytes of the smallest objects.
        ReachedCount = count <= Array.MaxLength ? (int)count : throw new NotSupportedException($"The heap has {count:N0} live objects; at most {Array.MaxLength:N0} can be indexed.");
        _segmentRanks[^1] = ReachedCount;
    }

    /// <summary>
    /// The number of a reached object, in address order, once <see cref="BuildIndex"/> has run; -1 for an address that no
    /// reference reached. An address inside an object but not at its start may share its slot and get its number.
    /// </summary>
    public int IndexOf(ulong address)
    {
        if (!TryLocate(address, out int segment, out ulong slot) || _reached[segment] is not { } bits)
        {
            return -1;
        }

        ulong word = bits[slot >> 6];
        ulong bit = 1UL << (int)(slot & 63);
        if ((word & bit) == 0)
        {
            return -1;
        }

        (int[] segmentRanks, int[]?[] wordRanks) = Index;
        return segmentRanks[segment] + wordRanks[segment]![slot >> 6] + BitOperations.PopCount(word & (bit - 1));
    }

    /// <summary>The address of the reached object numbered <paramref name="index"/>.</summary>
    public ulong AddressOf(int index)
    {
        (int[] segmentRanks, int[]?[] wordRanks) = Index;
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ReachedCount);

        int segment = LastAtMost(segmentRanks.AsSpan(0, _segments.Length), index);
        int[] ranks = wordRanks[segment]!;
        int inSegment = index - segmentRanks[segment];
        int word = LastAtMost(ranks, inSegment);
        ulong bits = _reached[segment]![word];
        for (int skip = inSegment - ranks[word]; skip > 0; skip--)
        {
            bits &= bits - 1;
        }

        return Address(segment, ((ulong)word << 6) + (ulong)BitOperations.TrailingZeroCount(bits));
    }

    /// <summary>The addresses of the reached objects, in address order, so the n-th is the object numbered n.</summary>
    public IEnumerable<ulong> Reached()
    {
        for (int segment = 0; segment < _segments.Length; segment++)
        {
            if (_reached[segment] is not { } bits)
            {
                continue;
            }

            for (int word = 0; word < bits.Length; word++)
            {
                for (ulong remaining = bits[word]; remaining != 0; remaining &= remaining - 1)
                {
                    yield return Address(segment, ((ulong)word << 6) + (ulong)BitOperations.TrailingZeroCount(remaining));
                }
            }
        }
    }

    private ulong Address(int segment, ulong slot) => _segments[segment].Start + (slot << _shift) + (Get(_secondHalf[segment], slot) ? HalfSlot : 0);

    private (int[] SegmentRanks, int[]?[] WordRanks) Index =>
        _segmentRanks is { } segments && _wordRanks is { } words ? (segments, words) : throw new InvalidOperationException("BuildIndex has not run.");

    // The last position whose value is at most the given one, in a non-decreasing list that starts at most at it. Of
    // equal values the last one is taken, so an empty segment or word is skipped.
    private static int LastAtMost(ReadOnlySpan<int> values, int value)
    {
        int low = 0;
        int high = values.Length - 1;
        while (low < high)
        {
            int middle = low + ((high - low + 1) / 2);
            if (values[middle] <= value)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    // A slot also holds addresses that are not its object's start, such as a stack word that points inside the object,
    // so an address is a reached object's only when the object starts exactly there.
    private bool TryLocateReached(ulong address, out int segment, out ulong slot) =>
        TryLocate(address, out segment, out slot) && Get(_reached[segment], slot) && Address(segment, slot) == address;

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
