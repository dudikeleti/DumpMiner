// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Dumps;

/// <summary>Reads target memory at <paramref name="address"/> and returns the number of bytes read.</summary>
internal delegate int ReadMemory(ulong address, Span<byte> buffer);

/// <summary>
/// Measures how much of the managed heap a dump holds. Dumps written without the heap still list every GC segment, so
/// the segments' size alone makes a heap-less dump look complete.
/// </summary>
internal static class HeapCoverage
{
    private const ulong PageSize = 0x1000;

    /// <summary>
    /// Returns the share of the bytes of the heap's object ranges that the dump holds: 1 only when it holds every one,
    /// and 0 when the runtime lists no objects, which no running process has.
    /// </summary>
    public static double Measure(IDataReader reader, ClrHeap heap, CancellationToken cancellationToken)
    {
        (ulong Start, ulong End)[] objects = [.. heap.Segments.Select(s => (s.ObjectRange.Start, s.ObjectRange.End)).Where(r => r.End > r.Start)];
        ulong total = objects.Aggregate(0UL, (sum, r) => sum + (r.End - r.Start));
        if (total == 0)
        {
            return 0;
        }

        // An ELF core's regions are its loaded segments, so they say what the file holds. Other readers' regions may
        // describe the process's whole address space, so their dumps are probed page by page.
        ulong held = reader is IMemoryRegionReader regions && reader.TargetPlatform == OSPlatform.Linux
            ? HeldInRegions(reader.Read, regions.EnumerateMemoryRegions().Select(r => (r.BaseAddress, r.BaseAddress + r.Size)), objects, cancellationToken)
            : HeldByProbing(reader.Read, objects, cancellationToken);
        return Ratio(held, total);
    }

    /// <summary>A share that is 1 only when nothing is missing, however large the heap.</summary>
    internal static double Ratio(ulong held, ulong total) =>
        held >= total ? 1 : Math.Min((double)held / total, Math.BitDecrement(1.0));

    /// <summary>
    /// Counts the bytes of <paramref name="objects"/> inside <paramref name="regions"/>. A truncated dump still lists the
    /// regions it lost, so each overlap counts only when its first and last bytes can be read; otherwise its pages are probed.
    /// </summary>
    internal static ulong HeldInRegions(ReadMemory read, IEnumerable<(ulong Start, ulong End)> regions, IReadOnlyList<(ulong Start, ulong End)> objects, CancellationToken cancellationToken)
    {
        List<(ulong Start, ulong End)> merged = Merge(regions);
        ulong held = 0;
        foreach (var range in objects.OrderBy(r => r.Start))
        {
            foreach (var region in merged)
            {
                ulong start = Math.Max(range.Start, region.Start), end = Math.Min(range.End, region.End);
                if (start >= end)
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                held += Readable(read, start) && Readable(read, end - 1) ? end - start : HeldByProbing(read, [(start, end)], cancellationToken);
            }
        }

        return held;
    }

    /// <summary>Counts the bytes of <paramref name="objects"/> on pages the dump can read.</summary>
    internal static ulong HeldByProbing(ReadMemory read, IReadOnlyList<(ulong Start, ulong End)> objects, CancellationToken cancellationToken)
    {
        ulong held = 0, pages = 0;
        foreach (var (start, end) in objects)
        {
            for (ulong page = start & ~(PageSize - 1); page < end; page += PageSize)
            {
                if (++pages % 4096 == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                ulong from = Math.Max(page, start), to = Math.Min(page + PageSize, end);
                if (Readable(read, from))
                {
                    held += to - from;
                }
            }
        }

        return held;
    }

    private static bool Readable(ReadMemory read, ulong address)
    {
        Span<byte> one = stackalloc byte[1];
        return read(address, one) == 1;
    }

    private static List<(ulong Start, ulong End)> Merge(IEnumerable<(ulong Start, ulong End)> regions)
    {
        var merged = new List<(ulong Start, ulong End)>();
        foreach (var (start, end) in regions.Where(r => r.End > r.Start).OrderBy(r => r.Start))
        {
            if (merged.Count > 0 && start <= merged[^1].End)
            {
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, end));
            }
            else
            {
                merged.Add((start, end));
            }
        }

        return merged;
    }
}
