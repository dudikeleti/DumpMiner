// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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
            top.Add(address, size);
            all.Add(address, size);
        }

        Assert.Equal(objects.Length, top.Count);
        Assert.Equal(objects.Sum(static o => (long)o.Size), top.Bytes);
        Assert.Equal((all.Count, all.Bytes), (top.Count, top.Bytes));
        Assert.Equal(sorted[..Math.Min(keep, sorted.Length)], Kept(top));
        Assert.Equal(sorted, Kept(all));
    }

    private static (ulong Address, ulong Size)[] Kept(ObjectCollector collector)
    {
        (LargeArray<(ulong Address, ulong Size)> objects, int count) = collector.TakeSorted();
        using IDisposable owner = objects;
        return objects.Span[..count].ToArray();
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
