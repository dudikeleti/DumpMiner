// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Analysis;

public sealed class ObjectMarksTests
{
    private const ulong First = 0x1000_0000;
    private const ulong Second = 0x2000_0000;

    private static ObjectMarks Create() => new([new MemoryRange(Second, Second + 0x1000), new MemoryRange(First, First + 0x1000)], pointerSize: 8);

    [Fact]
    public void A_second_reference_makes_an_object_shared()
    {
        ObjectMarks marks = Create();

        Assert.Equal(Reach.First, marks.AddReference(First + 0x40));
        Assert.False(marks.IsShared(First + 0x40));
        Assert.Equal(Reach.Again, marks.AddReference(First + 0x40));
        Assert.True(marks.IsShared(First + 0x40));
    }

    [Fact]
    public void Objects_in_adjacent_slots_are_marked_separately()
    {
        ObjectMarks marks = Create();

        marks.AddReference(First);
        marks.AddReference(First + 0x18);

        Assert.Equal(Reach.First, marks.AddReference(First + 0x30));
        Assert.False(marks.IsShared(First));
        Assert.False(marks.IsShared(First + 0x18));
    }

    [Fact]
    public void An_extra_referrer_counts_only_for_a_reached_object()
    {
        ObjectMarks marks = Create();
        marks.AddReference(First + 0x100);

        marks.AddReferrer(First + 0x100);
        marks.AddReferrer(First + 0x200);

        Assert.True(marks.IsShared(First + 0x100));
        Assert.False(marks.IsReached(First + 0x200));
        Assert.False(marks.IsShared(First + 0x200));
    }

    [Theory]
    [InlineData(0x40UL)]
    [InlineData(0x48UL)]
    public void Another_address_in_the_slot_of_a_reached_object_is_not_that_object(ulong start)
    {
        ObjectMarks marks = Create();
        marks.AddReference(First + start);

        foreach (ulong other in new[] { start + 1, start ^ 8, start + 7 }.Select(static offset => First + offset))
        {
            Assert.False(marks.IsReached(other));
            marks.AddReferrer(other);
        }

        Assert.True(marks.IsReached(First + start));
        Assert.True(marks.IsSingle(First + start));
    }

    [Fact]
    public void Only_an_object_reached_once_has_a_single_referrer()
    {
        ObjectMarks marks = Create();

        Assert.False(marks.IsSingle(First + 0x20));
        marks.AddReference(First + 0x20);
        Assert.True(marks.IsSingle(First + 0x20));
        marks.AddReferrer(First + 0x20);
        Assert.False(marks.IsSingle(First + 0x20));
    }

    [Fact]
    public void In_a_32_bit_heap_objects_8_bytes_apart_are_marked_separately()
    {
        ObjectMarks marks = new([new MemoryRange(First, First + 0x100)], pointerSize: 4);

        marks.AddReference(First + 0x0C);
        marks.AddReference(First + 0x18);

        Assert.True(marks.IsSingle(First + 0x0C));
        Assert.True(marks.IsSingle(First + 0x18));
        Assert.Equal(Reach.First, marks.AddReference(First + 0x24));
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(First - 8)]
    [InlineData(First + 0x1000)]
    [InlineData(Second + 0x1000)]
    public void Addresses_outside_the_segments_are_not_in_the_heap(ulong address)
    {
        ObjectMarks marks = Create();

        Assert.False(marks.InHeap(address));
        Assert.Equal(Reach.OutsideHeap, marks.AddReference(address));
        marks.AddReferrer(address);
        Assert.False(marks.IsReached(address));
        Assert.Equal(0, marks.AllocatedBytes);
    }

    [Fact]
    public void Bits_are_allocated_only_for_segments_that_hold_a_reached_object()
    {
        ObjectMarks marks = Create();

        marks.AddReference(Second + 0x10);

        // 0x1000 bytes in 16-byte slots is 256 bits: 4 words, for reached objects only until one is shared.
        Assert.Equal(4 * sizeof(ulong), marks.AllocatedBytes);
        marks.AddReference(Second + 0x10);
        Assert.Equal(8 * sizeof(ulong), marks.AllocatedBytes);
    }

    [Fact]
    public void The_index_numbers_reached_objects_in_address_order_and_finds_them_again()
    {
        ObjectMarks marks = new([new MemoryRange(Second, Second + 0x10000), new MemoryRange(First + 8, First + 0x10008), new MemoryRange(0x3000_0000, 0x3000_1000)], pointerSize: 8);

        // Objects are 8-byte aligned, so they can start in either half of a 16-byte slot, here relative to a segment
        // that does not start on 16 bytes. The third segment has none and a whole word of the second has none.
        ulong[] objects = [First + 8, First + 0x20, First + 0x38, First + 0x2000, Second + 0x18, Second + 0x400, Second + 0xFFE8];
        foreach (ulong address in objects.Reverse())
        {
            marks.AddReference(address);
        }

        marks.BuildIndex();

        Assert.Equal(objects.Length, marks.ReachedCount);
        Assert.Equal(objects, marks.Reached());
        Assert.Equal(objects, Enumerable.Range(0, objects.Length).Select(marks.AddressOf));
        Assert.Equal(Enumerable.Range(0, objects.Length), objects.Select(marks.IndexOf));
        Assert.Equal(-1, marks.IndexOf(First + 0x50));
        Assert.Equal(-1, marks.IndexOf(0x4000_0000));
    }

    [Fact]
    public void The_index_numbers_32_bit_objects_in_either_half_of_their_slot()
    {
        ObjectMarks marks = new([new MemoryRange(First, First + 0x1000)], pointerSize: 4);
        ulong[] objects = [First + 4, First + 0x10, First + 0x24];
        foreach (ulong address in objects)
        {
            marks.AddReference(address);
        }

        marks.BuildIndex();

        Assert.Equal(objects, marks.Reached());
        Assert.Equal(objects, Enumerable.Range(0, objects.Length).Select(marks.AddressOf));
    }
}
