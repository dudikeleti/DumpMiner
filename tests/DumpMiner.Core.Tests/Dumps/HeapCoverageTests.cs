// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Tests.Dumps;

public sealed class HeapCoverageTests
{
    private const ulong Page = 0x1000;

    [Theory]
    [InlineData(5UL, 5UL, 1.0)]
    [InlineData(0UL, 5UL, 0.0)]
    [InlineData(3UL, 4UL, 0.75)]
    public void Ratio_is_held_over_total(ulong held, ulong total, double expected) =>
        Assert.Equal(expected, HeapCoverage.Ratio(held, total));

    [Fact]
    public void Ratio_is_below_one_when_a_single_byte_is_missing_from_a_huge_heap() =>
        Assert.True(HeapCoverage.Ratio(ulong.MaxValue - 1, ulong.MaxValue) < 1);

    [Fact]
    public void Probing_counts_the_bytes_of_readable_pages_only()
    {
        ReadMemory read = Pages(0x10, 0x12);
        (ulong, ulong)[] objects = [(0x10 * Page + 0x800, 0x13 * Page + 0x10)];

        // Half of page 0x10, all of page 0x12; page 0x11 and the start of page 0x13 are missing.
        Assert.Equal(0x800 + Page, HeapCoverage.HeldByProbing(read, objects, CancellationToken.None));
    }

    [Fact]
    public void Overlapping_regions_are_counted_once()
    {
        ReadMemory read = Pages(0x10, 0x11, 0x12, 0x13);
        (ulong, ulong)[] regions = [(0x10 * Page, 0x13 * Page), (0x11 * Page, 0x14 * Page), (0x12 * Page, 0x12 * Page + 0x10)];
        (ulong, ulong)[] objects = [(0x0F * Page, 0x15 * Page)];

        Assert.Equal(4 * Page, HeapCoverage.HeldInRegions(read, regions, objects, CancellationToken.None));
    }

    [Fact]
    public void A_region_the_dump_lost_part_of_is_probed()
    {
        // A truncated dump still lists the region, but its last pages cannot be read.
        ReadMemory read = Pages(0x10, 0x11);
        (ulong, ulong)[] regions = [(0x10 * Page, 0x14 * Page)];
        (ulong, ulong)[] objects = [(0x10 * Page, 0x14 * Page)];

        Assert.Equal(2 * Page, HeapCoverage.HeldInRegions(read, regions, objects, CancellationToken.None));
    }

    [Fact]
    public void Regions_and_probing_agree_when_the_regions_are_what_the_dump_holds()
    {
        ulong[] held = [0x10, 0x11, 0x14, 0x20, 0x21, 0x22];
        ReadMemory read = Pages(held);
        (ulong, ulong)[] regions = [.. held.Select(p => (p * Page, (p + 1) * Page))];
        (ulong, ulong)[] objects = [(0x10 * Page + 8, 0x15 * Page), (0x1F * Page, 0x22 * Page + 0x100), (0x30 * Page, 0x31 * Page)];

        ulong byProbing = HeapCoverage.HeldByProbing(read, objects, CancellationToken.None);

        Assert.Equal(byProbing, HeapCoverage.HeldInRegions(read, regions, objects, CancellationToken.None));
        Assert.Equal((2 * Page) - 8 + Page + (2 * Page) + 0x100, byProbing);
    }

    private static ReadMemory Pages(params ulong[] readable)
    {
        var pages = readable.ToHashSet();
        return (address, buffer) => pages.Contains(address / Page) ? buffer.Length : 0;
    }
}
