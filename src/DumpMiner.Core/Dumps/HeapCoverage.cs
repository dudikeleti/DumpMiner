// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Memory;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Dumps;

/// <summary>The object that starts before an address on its segment, or <see langword="null"/> when none can be read.</summary>
internal delegate HeapObject? ObjectBefore(ulong address);

/// <summary>An object's address, size and whether it holds no references.</summary>
internal readonly record struct HeapObject(ulong Address, ulong Size, bool ReferenceFree);

/// <summary>What a dump holds of the managed heap.</summary>
/// <param name="Coverage">Share of the heap's object bytes in the dump; 1 only when it holds them all.</param>
/// <param name="Walkable">
/// Whether the heap was consistent when the dump was written and no reference is in a missing byte: each missing range is
/// inside the contents of an object that holds no references, or reads as zeros and runs to the end of an object.
/// </param>
internal readonly record struct HeapCoverageResult(double Coverage, bool Walkable);

/// <summary>
/// Measures how much of the managed heap a dump holds. Dumps written without the heap still list every GC segment, so
/// the segments' size alone makes a heap-less dump look complete.
/// </summary>
internal static class HeapCoverage
{
    private const ulong PageSize = 0x1000;

    // Objects start on 8-byte boundaries, so less than this much padding follows the last byte of one.
    private const ulong ObjectAlignment = 8;

    /// <summary>
    /// The most pages one measure probes, 64 GiB: past them, the rest counts as missing. A damaged dump can describe
    /// segments of exabytes, which probing page by page would never finish; an intact dump is probed this far only when
    /// it lists none of its memory and has a heap this large.
    /// </summary>
    internal const ulong MaxProbedPages = 1UL << 24;

    /// <summary>
    /// Measures the heap's object ranges against <paramref name="fileRanges"/>, the ranges the dump file's own index lists,
    /// when known. No objects at all, which no running process has, counts as nothing held.
    /// </summary>
    public static HeapCoverageResult Measure(IDataReader reader, ClrHeap heap, IReadOnlyList<(ulong Start, ulong End)>? fileRanges, CancellationToken cancellationToken)
    {
        (ulong Start, ulong End)[] objects = ObjectRanges(heap);
        if (objects.Length == 0)
        {
            return new HeapCoverageResult(0, Walkable: false);
        }

        // An ELF core's regions are its loaded segments, so they say what the file holds. Other dumps use the file's own
        // index when it can be read, and are probed page by page otherwise.
        IEnumerable<(ulong Start, ulong End)>? held = fileRanges
            ?? (reader is IMemoryRegionReader regions && reader.TargetPlatform == OSPlatform.Linux
                ? regions.EnumerateMemoryRegions().Select(r => (r.BaseAddress, r.BaseAddress + r.Size))
                : null);
        var unlisted = new List<(ulong Start, ulong End)>();
        var budget = new ProbeBudget(MaxProbedPages);
        List<(ulong Start, ulong End)> missing = held is null
            ? MissingByProbing(reader.Read, objects, cancellationToken, budget)
            : MissingFromRegions(reader.Read, held, objects, cancellationToken, unlisted, budget);

        ulong total = Length(objects);
        return new HeapCoverageResult(
            Ratio(total - Length(missing), total),
            Walkable(heap.CanWalkHeap, missing, ObjectBefore, (ulong)reader.PointerSize, reader.TargetPlatform == OSPlatform.OSX ? unlisted : []));

        HeapObject? ObjectBefore(ulong address)
        {
            try
            {
                return heap.FindPreviousObjectOnSegment(address, carefully: true) is { IsValid: true } o ? new HeapObject(o.Address, o.Size, o.Type?.ContainsPointers == false) : null;
            }
            catch (NullReferenceException)
            {
                // What ClrMD throws at an object whose type the dump lost.
                return null;
            }
        }
    }

    /// <summary>
    /// Whether a heap walk sees every object and reference. A dump written in the middle of a garbage collection can hold
    /// every byte and still have objects the walk cannot step over, so it never counts as walkable. <c>zeroFilled</c> are
    /// the missing ranges known to read as zeros in the process. On macOS, createdump, which dotnet-dump and the runtime
    /// use, leaves out exactly the memory regions the process never touched, so the ranges a dump's index does not list
    /// are such ranges; a range it lists but cannot read was lost, as in a truncated file.
    /// </summary>
    internal static bool Walkable(bool canWalkHeap, IEnumerable<(ulong Start, ulong End)> missing, ObjectBefore objectBefore, ulong pointerSize, IReadOnlyCollection<(ulong Start, ulong End)> zeroFilled) =>
        canWalkHeap && missing.All(range => InsideContents(range, objectBefore, pointerSize)
            || (zeroFilled.Contains(range) && EndOfObject(range, objectBefore, pointerSize)));

    /// <summary>The address ranges of the heap's segments that hold objects.</summary>
    internal static (ulong Start, ulong End)[] ObjectRanges(ClrHeap heap) =>
        [.. heap.Segments.Select(s => (s.ObjectRange.Start, s.ObjectRange.End)).Where(r => r.End > r.Start)];

    /// <summary>A share that is 1 only when nothing is missing, however large the heap.</summary>
    internal static double Ratio(ulong held, ulong total) =>
        held >= total ? 1 : Math.Min((double)held / total, Math.BitDecrement(1.0));

    /// <summary>
    /// Whether <paramref name="missing"/> lies past the header of one object that holds no references, so a heap walk
    /// can step over it and no reference is lost. macOS dumps leave out pages a process never touched, such as the
    /// unwritten part of a large byte array.
    /// </summary>
    internal static bool InsideContents((ulong Start, ulong End) missing, ObjectBefore objectBefore, ulong pointerSize) =>
        objectBefore(missing.Start) is { ReferenceFree: true } o
        && missing.Start >= o.Address + (2 * pointerSize)
        && missing.End <= o.Address + o.Size;

    /// <summary>
    /// Whether <paramref name="missing"/> runs from past an object's header to its end. When it reads as zeros, it holds
    /// only null references, and a walk, which stops reading an object where the dump stops, loses none after it. A
    /// collection's array grown into memory the process never touched has such an end.
    /// </summary>
    internal static bool EndOfObject((ulong Start, ulong End) missing, ObjectBefore objectBefore, ulong pointerSize) =>
        objectBefore(missing.Start) is { } o
        && missing.Start >= o.Address + (2 * pointerSize)
        && missing.End >= o.Address + o.Size
        && missing.End - (o.Address + o.Size) < ObjectAlignment;

    /// <summary>
    /// Returns the parts of <paramref name="objects"/> outside <paramref name="regions"/>. A truncated dump still lists the
    /// regions it lost, so an overlap counts as held only when its first and last bytes can be read; otherwise it is probed.
    /// The parts no region lists also go to <paramref name="unlisted"/>, when given.
    /// </summary>
    internal static List<(ulong Start, ulong End)> MissingFromRegions(ReadMemory read, IEnumerable<(ulong Start, ulong End)> regions, IReadOnlyList<(ulong Start, ulong End)> objects, CancellationToken cancellationToken, List<(ulong Start, ulong End)>? unlisted = null, ProbeBudget? budget = null)
    {
        budget ??= new ProbeBudget(MaxProbedPages);
        IReadOnlyList<AddressRange> merged = AddressRanges.From(regions.Select(static r => new AddressRange(r.Start, r.End))).Ranges;
        var missing = new List<(ulong Start, ulong End)>();
        int first = 0;
        foreach (var (start, end) in objects.OrderBy(r => r.Start))
        {
            // Both lists are sorted, so a region that ends before this range also ends before every later one.
            while (first < merged.Count && merged[first].End <= start)
            {
                first++;
            }

            ulong next = start;
            for (int i = first; i < merged.Count && merged[i].Start < end; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ulong from = Math.Max(start, merged[i].Start), to = Math.Min(end, merged[i].End);
                AddUnlisted(next, from);
                if (!Readable(read, from) || !Readable(read, to - 1))
                {
                    foreach (var (a, b) in MissingByProbing(read, [(from, to)], cancellationToken, budget))
                    {
                        Add(missing, a, b);
                    }
                }

                next = to;
            }

            AddUnlisted(next, end);
        }

        return missing;

        void AddUnlisted(ulong start, ulong end)
        {
            Add(missing, start, end);
            if (unlisted is not null)
            {
                Add(unlisted, start, end);
            }
        }
    }

    /// <summary>
    /// Returns the parts of <paramref name="objects"/> on pages the dump cannot read, and those past the pages
    /// <paramref name="budget"/> allows.
    /// </summary>
    internal static List<(ulong Start, ulong End)> MissingByProbing(ReadMemory read, IReadOnlyList<(ulong Start, ulong End)> objects, CancellationToken cancellationToken, ProbeBudget? budget = null)
    {
        budget ??= new ProbeBudget(MaxProbedPages);
        var missing = new List<(ulong Start, ulong End)>();
        ulong pages = 0;
        foreach (var (start, end) in objects)
        {
            for (ulong page = start & ~(PageSize - 1); page < end; page += PageSize)
            {
                ulong from = Math.Max(page, start);
                if (!budget.Take())
                {
                    Add(missing, from, end);
                    break;
                }

                if (++pages % 4096 == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (!Readable(read, from))
                {
                    Add(missing, from, Math.Min(page + PageSize, end));
                }
            }
        }

        return missing;
    }

    internal static ulong Length(IEnumerable<(ulong Start, ulong End)> ranges) =>
        ranges.Aggregate(0UL, (sum, r) => sum + (r.End - r.Start));

    /// <summary>Adds a range, joining it to the last one when they touch.</summary>
    private static void Add(List<(ulong Start, ulong End)> ranges, ulong start, ulong end)
    {
        if (start >= end)
        {
            return;
        }

        if (ranges.Count > 0 && ranges[^1].End == start)
        {
            ranges[^1] = (ranges[^1].Start, end);
        }
        else
        {
            ranges.Add((start, end));
        }
    }

    private static bool Readable(ReadMemory read, ulong address)
    {
        Span<byte> one = stackalloc byte[1];
        return read(address, one) == 1;
    }
}

/// <summary>The pages that one measure of heap coverage may still probe.</summary>
internal sealed class ProbeBudget(ulong pages)
{
    private ulong _pages = pages;

    /// <summary>Takes one page, or returns <see langword="false"/> when none is left.</summary>
    public bool Take()
    {
        if (_pages == 0)
        {
            return false;
        }

        _pages--;
        return true;
    }
}
