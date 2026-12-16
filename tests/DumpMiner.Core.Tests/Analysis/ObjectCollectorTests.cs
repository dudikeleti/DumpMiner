// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ObjectCollectorTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(500)]
    [InlineData(5_000)]
    public void Keeping_the_largest_gives_the_start_of_the_whole_sorted_list(int keep)
    {
        (ulong Address, ulong Size)[] objects = Objects(seed: keep);
        (ulong Address, ulong Size)[] sorted = [.. objects.OrderByDescending(static o => o.Size).ThenBy(static o => o.Address)];

        using ObjectCollector top = new(keep);
        using ObjectCollector all = new(keep: null);
        foreach ((ulong address, ulong size) in objects)
        {
            top.Add(address, size, live: true);
            all.Add(address, size, live: true);
        }

        Assert.Equal(objects.Length, top.Count);
        Assert.Equal(objects.Sum(static o => (long)o.Size), top.Bytes);
        Assert.Equal((all.Count, all.Bytes), (top.Count, top.Bytes));
        Assert.Equal(sorted[..Math.Min(keep, sorted.Length)], Kept(top));
        Assert.Equal(sorted, Kept(all));
    }

    [Theory]
    [InlineData(0x1000UL, 24UL, true)]
    [InlineData(0x7FFF_FFFF_FFF8UL, 0x1_0000_0000UL, false)]
    public void A_listed_object_keeps_its_address_size_and_liveness_in_16_bytes(ulong address, ulong size, bool live)
    {
        var listed = new ListedObject(address, size, live);

        Assert.Equal((address, size, live), (listed.Address, listed.Size, listed.Live));
        Assert.Equal(16, Unsafe.SizeOf<ListedObject>());
    }

    private static (ulong Address, ulong Size)[] Kept(ObjectCollector collector)
    {
        (LargeArray<ListedObject> objects, int count) = collector.TakeSorted();
        using IDisposable owner = objects;
        return [.. objects.Span[..count].ToArray().Select(static o => (o.Address, o.Size))];
    }

    // Few distinct sizes, so that many objects tie on size and the address decides.
    private static (ulong Address, ulong Size)[] Objects(int seed)
    {
        Random random = new(seed);
        return [.. Enumerable.Range(0, 3_000)
            .Select(i => (Address: 0x1000 + ((ulong)random.Next(1_000_000) * 8), Size: 24 + ((ulong)random.Next(40) * 8)))
            .DistinctBy(static o => o.Address)];
    }
}
