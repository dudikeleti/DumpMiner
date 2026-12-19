// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Analysis;

public sealed class ObjectLayoutTests
{
    // The fields of a class as .NET 11 lays them out on 64-bit (read with SOS dumpobj and db from a probe dump): a
    // reference first, then a long, an int, a byte, and a struct of a byte and a long, which pads the byte to 8.
    [Fact]
    public void Fields_lie_at_their_offsets_with_padding_where_no_field_is()
    {
        List<LayoutPart> parts = [.. ObjectLayouts.Head(8)];
        ObjectLayouts.Fields(parts, [Field("Small", 28), Field("Other", 8), Field("Big", 16), Field("Count", 24), Field("Pad.Flag", 32), Field("Pad.Total", 40)], [1, 8, 8, 4, 1, 8], end: 48);
        ObjectLayouts.Close(parts, 48);

        Assert.Equal(
            [
                (-8L, 4L, LayoutPartKind.HeaderPadding, (string?)null),
                (-4, 4, LayoutPartKind.HeaderWord, null),
                (0, 8, LayoutPartKind.MethodTable, null),
                (8, 8, LayoutPartKind.Field, "Other"),
                (16, 8, LayoutPartKind.Field, "Big"),
                (24, 4, LayoutPartKind.Field, "Count"),
                (28, 1, LayoutPartKind.Field, "Small"),
                (29, 3, LayoutPartKind.Padding, null),
                (32, 1, LayoutPartKind.Field, "Pad.Flag"),
                (33, 7, LayoutPartKind.Padding, null),
                (40, 8, LayoutPartKind.Field, "Pad.Total"),
            ],
            parts.Select(p => (p.Offset, p.Size, p.Kind, p.Field)));
    }

    // An object with no fields still takes the smallest size the GC allocates: 24 bytes on 64-bit, 12 on 32-bit.
    [Theory]
    [InlineData(8, 16)]
    [InlineData(4, 8)]
    public void An_object_without_fields_pads_to_the_smallest_object(int pointerSize, long end)
    {
        List<LayoutPart> parts = [.. ObjectLayouts.Head(pointerSize)];
        ObjectLayouts.Fields(parts, [], [], end);
        ObjectLayouts.Close(parts, end);

        Assert.Equal((pointerSize, end - pointerSize, LayoutPartKind.Padding), (parts[^1].Offset, parts[^1].Size, parts[^1].Kind));
        Assert.Equal(pointerSize == 8 ? 4 : 3, parts.Count);
    }

    // A struct field whose fields are not listed has no known size: it runs to the next field, or to the object's end.
    [Fact]
    public void A_struct_whose_fields_are_not_listed_runs_to_the_next_field()
    {
        List<LayoutPart> parts = [.. ObjectLayouts.Head(8)];
        ObjectLayouts.Fields(parts, [Field("_state", 8), Field("_task", 24), Field("_tail", 32)], [0, 8, 0], end: 40);
        ObjectLayouts.Close(parts, 40);

        Assert.Equal(
            [(8L, 16L, LayoutPartKind.UnlistedStruct), (24, 8, LayoutPartKind.Field), (32, 8, LayoutPartKind.UnlistedStruct)],
            parts.Skip(3).Select(p => (p.Offset, p.Size, p.Kind)));
    }

    // ArrayBase in object.h: the length takes a pointer-sized slot; a multidimensional array, and a one-dimensional one
    // whose lower bound may be other than 0 (T[*]), then keeps a 32-bit length per dimension and a 32-bit lower bound
    // per dimension. A .NET 11 probe's Int64[*] has its elements at +24 and its int[2,3] at +32.
    [Theory]
    [InlineData(true, 1, 8, 24, 24L)]
    [InlineData(true, 2, 8, 32, 32L)]
    [InlineData(true, 3, 8, 40, 40L)]
    [InlineData(true, 2, 4, 24, 24L)]
    [InlineData(false, 1, 8, 16, 16L)]
    public void An_array_with_bounds_keeps_a_length_and_a_lower_bound_per_dimension(bool hasBounds, int rank, int pointerSize, long start, long next)
    {
        List<LayoutPart> parts = [];

        Assert.Equal(next, ObjectLayouts.Bounds(parts, hasBounds, rank, pointerSize, start));
        Assert.Equal(
            hasBounds ? [(2L * pointerSize, 8L * rank, LayoutPartKind.ArrayBounds, (int?)rank)] : [],
            parts.Select(p => (p.Offset, p.Size, p.Kind, p.Count)));
    }

    // Bounds that would run past where the runtime says the elements start are not shown as bounds.
    [Fact]
    public void Bounds_that_overrun_the_elements_are_left_out()
    {
        List<LayoutPart> parts = [];

        Assert.Equal(16, ObjectLayouts.Bounds(parts, hasBounds: true, rank: 2, pointer: 8, start: 24));
        Assert.Empty(parts);
    }

    // gcpriv.h: Align rounds a small object to DATA_ALIGNMENT, a pointer's size, and a large or pinned one to 8 bytes
    // (ALIGNCONST_LARGE), on 32-bit too. byte[5] is 29 bytes on 64-bit and takes 32.
    [Theory]
    [InlineData(8, GCSegmentKind.Generation0, 29, 32)]
    [InlineData(8, GCSegmentKind.Generation2, 24, 24)]
    [InlineData(4, GCSegmentKind.Ephemeral, 26, 28)]
    [InlineData(4, GCSegmentKind.Large, 26, 32)]
    [InlineData(4, GCSegmentKind.Pinned, 85_013, 85_016)]
    [InlineData(4, null, 13, 16)]
    public void The_heap_rounds_an_objects_size_to_its_alignment(int pointerSize, GCSegmentKind? kind, long size, long aligned) =>
        Assert.Equal(aligned, ObjectLayouts.Aligned(size, ObjectLayouts.Alignment(pointerSize, kind)));

    private static ObjectField Field(string name, int offset) => new()
    {
        Name = name,
        StoredName = null,
        DeclaringType = null,
        Type = null,
        TypeMethodTable = null,
        Offset = offset,
        Token = null,
        Kind = ObjectValueKind.Value,
        StructNote = null,
        Value = null,
        EnumMember = null,
        Address = null,
        ObjectType = null,
    };
}
