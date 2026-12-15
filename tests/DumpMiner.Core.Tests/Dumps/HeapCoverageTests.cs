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
    public void Probing_returns_the_unreadable_parts_joined()
    {
        ReadMemory read = Pages(0x10, 0x13);
        (ulong, ulong)[] objects = [(0x10 * Page + 0x800, 0x13 * Page + 0x10), (0x20 * Page, 0x20 * Page + 0x10)];

        Assert.Equal([(0x11 * Page, 0x13 * Page), (0x20 * Page, 0x20 * Page + 0x10)], HeapCoverage.MissingByProbing(read, objects, CancellationToken.None));
    }

    [Fact]
    public void Probing_stops_where_its_budget_ends_and_counts_the_rest_as_missing()
    {
        // A damaged dump can describe a segment of exabytes.
        ReadMemory read = Pages(0x10, 0x11, 0x12, 0x13);
        (ulong, ulong)[] objects = [(0x10 * Page, 0x8000_0000_0000_0000), (0x9000_0000_0000_0000, 0x9000_0000_0001_0000)];

        var missing = HeapCoverage.MissingByProbing(read, objects, CancellationToken.None, new ProbeBudget(3));

        Assert.Equal([(0x13 * Page, 0x8000_0000_0000_0000), (0x9000_0000_0000_0000, 0x9000_0000_0001_0000)], missing);
    }

    [Fact]
    public void Overlapping_regions_are_counted_once()
    {
        ReadMemory read = Pages(0x10, 0x11, 0x12, 0x13);
        (ulong, ulong)[] regions = [(0x10 * Page, 0x13 * Page), (0x11 * Page, 0x14 * Page), (0x12 * Page, 0x12 * Page + 0x10)];
        (ulong, ulong)[] objects = [(0x0F * Page, 0x15 * Page)];

        Assert.Equal([(0x0F * Page, 0x10 * Page), (0x14 * Page, 0x15 * Page)], HeapCoverage.MissingFromRegions(read, regions, objects, CancellationToken.None));
    }

    [Fact]
    public void A_region_the_dump_lost_part_of_is_probed()
    {
        // A truncated dump still lists the region, but its last pages cannot be read.
        ReadMemory read = Pages(0x10, 0x11);
        (ulong, ulong)[] regions = [(0x10 * Page, 0x14 * Page)];
        (ulong, ulong)[] objects = [(0x10 * Page, 0x14 * Page)];

        Assert.Equal([(0x12 * Page, 0x14 * Page)], HeapCoverage.MissingFromRegions(read, regions, objects, CancellationToken.None));
    }

    [Fact]
    public void Only_the_parts_no_region_lists_are_unlisted()
    {
        // Page 0x12 is listed but lost, as in a truncated file; pages 0x13 and 0x14 are not listed at all. Joined, the
        // missing range is not an unlisted one, so it never counts as reading as zeros.
        ReadMemory read = Pages(0x10, 0x11, 0x20);
        (ulong, ulong)[] regions = [(0x10 * Page, 0x13 * Page), (0x20 * Page, 0x21 * Page)];
        (ulong, ulong)[] objects = [(0x10 * Page, 0x15 * Page), (0x18 * Page, 0x21 * Page)];
        var unlisted = new List<(ulong Start, ulong End)>();

        var missing = HeapCoverage.MissingFromRegions(read, regions, objects, CancellationToken.None, unlisted);

        Assert.Equal([(0x12 * Page, 0x15 * Page), (0x18 * Page, 0x20 * Page)], missing);
        Assert.Equal([(0x13 * Page, 0x15 * Page), (0x18 * Page, 0x20 * Page)], unlisted);
    }

    [Fact]
    public void Regions_and_probing_agree_when_the_regions_are_what_the_dump_holds()
    {
        ulong[] held = [0x10, 0x11, 0x14, 0x20, 0x21, 0x22];
        ReadMemory read = Pages(held);
        (ulong, ulong)[] regions = [.. held.Select(p => (p * Page, (p + 1) * Page))];
        (ulong, ulong)[] objects = [(0x10 * Page + 8, 0x15 * Page), (0x1F * Page, 0x22 * Page + 0x100), (0x30 * Page, 0x31 * Page)];

        var byProbing = HeapCoverage.MissingByProbing(read, objects, CancellationToken.None);

        Assert.Equal(byProbing, HeapCoverage.MissingFromRegions(read, regions, objects, CancellationToken.None));
        Assert.Equal((2 * Page) + Page + Page, HeapCoverage.Length(byProbing));
    }

    [Theory]
    [InlineData(0x2000UL, 0x3000UL, true)] // inside the array's data
    [InlineData(0x1008UL, 0x2000UL, false)] // covers the array's length
    [InlineData(0x2000UL, 0x5010UL, false)] // runs into the next object's header
    public void A_hole_is_walkable_only_inside_the_data_of_one_reference_free_object(ulong start, ulong end, bool walkable)
    {
        var array = new HeapObject(0x1000, 0x4000, ReferenceFree: true);

        Assert.Equal(walkable, HeapCoverage.InsideContents((start, end), _ => array, pointerSize: 8));
    }

    [Fact]
    public void A_hole_in_an_object_that_holds_references_is_not_walkable()
    {
        var array = new HeapObject(0x1000, 0x4000, ReferenceFree: false);

        Assert.False(HeapCoverage.InsideContents((0x2000, 0x3000), _ => array, pointerSize: 8));
        Assert.False(HeapCoverage.InsideContents((0x2000, 0x3000), _ => null, pointerSize: 8));
    }

    [Fact]
    public void A_heap_caught_in_a_garbage_collection_is_not_walkable_even_with_every_byte()
    {
        var array = new HeapObject(0x1000, 0x4000, ReferenceFree: true);

        Assert.True(HeapCoverage.Walkable(canWalkHeap: true, [], _ => null, pointerSize: 8, zeroFilled: []));
        Assert.True(HeapCoverage.Walkable(canWalkHeap: true, [(0x2000, 0x3000)], _ => array, pointerSize: 8, zeroFilled: []));
        Assert.False(HeapCoverage.Walkable(canWalkHeap: false, [], _ => null, pointerSize: 8, zeroFilled: []));
        Assert.False(HeapCoverage.Walkable(canWalkHeap: false, [(0x2000, 0x3000)], _ => array, pointerSize: 8, zeroFilled: []));
    }

    [Theory]
    [InlineData(0x2000UL, 0x5000UL, true)] // the rest of the array
    [InlineData(0x2000UL, 0x4000UL, false)] // elements after it are not read
    [InlineData(0x1008UL, 0x5000UL, false)] // covers the array's length
    [InlineData(0x2000UL, 0x5010UL, false)] // runs into the next object's header
    public void A_hole_that_reads_as_zeros_must_run_to_the_end_of_its_object(ulong start, ulong end, bool walkable)
    {
        var array = new HeapObject(0x1000, 0x4000, ReferenceFree: false);

        Assert.Equal(walkable, HeapCoverage.EndOfObject((start, end), _ => array, pointerSize: 8));
    }

    [Fact]
    public void A_hole_that_reads_as_zeros_may_include_the_padding_after_its_object()
    {
        var odd = new HeapObject(0x1000, 0x3FFC, ReferenceFree: false);

        Assert.True(HeapCoverage.EndOfObject((0x2000, 0x5000), _ => odd, pointerSize: 8));
        Assert.False(HeapCoverage.EndOfObject((0x2000, 0x5008), _ => odd, pointerSize: 8));
    }

    [Fact]
    public void An_unlisted_hole_at_the_end_of_an_array_of_references_is_walkable_only_when_it_reads_as_zeros()
    {
        // A macOS dump leaves out the regions a process never touched, such as the end of a dictionary's entries
        // after it grew; a lost region could have held references.
        var array = new HeapObject(0x1000, 0x4000, ReferenceFree: false);
        (ulong, ulong)[] tail = [(0x3000, 0x5000)];

        Assert.True(HeapCoverage.Walkable(canWalkHeap: true, tail, _ => array, pointerSize: 8, zeroFilled: tail));
        Assert.False(HeapCoverage.Walkable(canWalkHeap: true, tail, _ => array, pointerSize: 8, zeroFilled: []));
        Assert.False(HeapCoverage.Walkable(canWalkHeap: true, [(0x3000, 0x4000)], _ => array, pointerSize: 8, zeroFilled: [(0x3000, 0x4000)]));
        Assert.False(HeapCoverage.Walkable(canWalkHeap: false, tail, _ => array, pointerSize: 8, zeroFilled: tail));
    }

    private static ReadMemory Pages(params ulong[] readable)
    {
        var pages = readable.ToHashSet();
        return (address, buffer) => pages.Contains(address / Page) ? buffer.Length : 0;
    }
}
