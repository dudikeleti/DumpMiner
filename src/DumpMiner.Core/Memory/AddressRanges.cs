// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Memory;

/// <summary>A half-open address range.</summary>
internal readonly record struct AddressRange(ulong Start, ulong End)
{
    public ulong Length => End > Start ? End - Start : 0;

    /// <summary>Whether <paramref name="address"/> is in the range.</summary>
    public bool Contains(ulong address) => address >= Start && address < End;
}

/// <summary>A set of addresses kept as sorted, disjoint, non-adjacent ranges.</summary>
internal sealed class AddressRanges
{
    private readonly List<AddressRange> _ranges;

    private AddressRanges(List<AddressRange> ranges) => _ranges = ranges;

    public IReadOnlyList<AddressRange> Ranges => _ranges;

    public ulong Length
    {
        get
        {
            ulong total = 0;
            foreach (AddressRange range in _ranges)
            {
                total += range.Length;
            }

            return total;
        }
    }

    public static AddressRanges From(IEnumerable<AddressRange> ranges)
    {
        var merged = new List<AddressRange>();
        foreach (AddressRange range in ranges.Where(static r => r.End > r.Start).OrderBy(static r => r.Start))
        {
            if (merged.Count > 0 && range.Start <= merged[^1].End)
            {
                merged[^1] = merged[^1] with { End = Math.Max(merged[^1].End, range.End) };
            }
            else
            {
                merged.Add(range);
            }
        }

        return new(merged);
    }

    public AddressRanges Intersect(AddressRanges other)
    {
        var result = new List<AddressRange>();
        int i = 0, j = 0;
        while (i < _ranges.Count && j < other._ranges.Count)
        {
            AddressRange a = _ranges[i], b = other._ranges[j];
            ulong start = Math.Max(a.Start, b.Start), end = Math.Min(a.End, b.End);
            if (start < end)
            {
                result.Add(new(start, end));
            }

            if (a.End < b.End)
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return new(result);
    }

    public AddressRanges Subtract(AddressRanges other)
    {
        var result = new List<AddressRange>();
        int cursor = 0;
        foreach (AddressRange range in _ranges)
        {
            result.AddRange(other.Outside(range, ref cursor));
        }

        return new(result);
    }

    /// <summary>The index of the first range that ends after <paramref name="address"/>: a cursor for calls that start there.</summary>
    public int Seek(ulong address)
    {
        int low = 0, high = _ranges.Count;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (_ranges[middle].End <= address)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    public bool Contains(ulong address) => Seek(address) is var index && index < _ranges.Count && _ranges[index].Start <= address;

    /// <summary>
    /// The parts of <paramref name="range"/> outside this set. Calls with ranges in ascending order can share
    /// <paramref name="cursor"/>, which starts at 0, so the set is scanned once.
    /// </summary>
    public List<AddressRange> Outside(AddressRange range, ref int cursor)
    {
        var parts = new List<AddressRange>(1);
        while (cursor < _ranges.Count && _ranges[cursor].End <= range.Start)
        {
            cursor++;
        }

        ulong next = range.Start;
        for (int k = cursor; k < _ranges.Count && _ranges[k].Start < range.End; k++)
        {
            if (_ranges[k].Start > next)
            {
                parts.Add(new(next, _ranges[k].Start));
            }

            next = Math.Max(next, _ranges[k].End);
        }

        if (next < range.End)
        {
            parts.Add(new(next, range.End));
        }

        return parts;
    }

    /// <summary>
    /// How many bytes of <paramref name="range"/> are in this set. Calls with ranges in ascending order can share
    /// <paramref name="cursor"/>, which starts at 0, so the set is scanned once.
    /// </summary>
    public ulong Overlap(AddressRange range, ref int cursor)
    {
        while (cursor < _ranges.Count && _ranges[cursor].End <= range.Start)
        {
            cursor++;
        }

        ulong bytes = 0;
        for (int k = cursor; k < _ranges.Count && _ranges[k].Start < range.End; k++)
        {
            bytes += Math.Min(range.End, _ranges[k].End) - Math.Max(range.Start, _ranges[k].Start);
        }

        return bytes;
    }
}
