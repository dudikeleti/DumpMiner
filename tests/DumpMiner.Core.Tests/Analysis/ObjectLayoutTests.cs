// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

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
