// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The layout of arrays and strings at the byte level, checked against ClrMD and against the heap itself: the bounds a
/// multidimensional array keeps, the element type .NET Framework keeps in an array of references, a string's length and
/// terminator, and the room each object takes on the heap.
/// </summary>
public sealed class ArrayLayoutTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_array_type_keeps_its_bounds_and_elements_where_the_runtime_reads_them(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        int pointerSize = session.Runtime!.DataTarget.DataReader.PointerSize;
        ClrObject[] arrays = [.. session.Runtime.Heap.EnumerateObjects()
            .Where(o => o is { IsValid: true, IsFree: false, Type.IsArray: true })
            .GroupBy(o => o.Type!.MethodTable)
            .Select(g => g.First())];
        Assert.NotEmpty(arrays);

        foreach (ClrObject obj in arrays)
        {
            ObjectLayout layout = Layout(session, obj);
            ClrArray array = obj.AsArray();
            byte[] bytes = Convert.FromHexString(layout.Bytes!);
            LayoutPart length = Assert.Single(layout.Parts, p => p.Kind == LayoutPartKind.ArrayLength);
            Assert.Equal((long)pointerSize, length.Offset);
            Assert.Equal(array.Length, Int32At(bytes, pointerSize, length.Offset));

            // A multidimensional array, and a one-dimensional one whose lower bound may be other than 0, keeps a length
            // and a lower bound for each dimension; a vector (T[]) keeps neither.
            LayoutPart[] bounds = [.. layout.Parts.Where(p => p.Kind == LayoutPartKind.ArrayBounds)];
            if (obj.Type!.ElementType == ClrElementType.Array)
            {
                LayoutPart part = Assert.Single(bounds);
                Assert.Equal((2L * pointerSize, 8L * array.Rank, (long?)array.Rank), (part.Offset, part.Size, (long?)part.Count));
                for (int dimension = 0; dimension < array.Rank; dimension++)
                {
                    Assert.Equal(array.GetLength(dimension), Int32At(bytes, pointerSize, part.Offset + (4 * dimension)));
                    Assert.Equal(array.GetLowerBound(dimension), Int32At(bytes, pointerSize, part.Offset + (4 * (array.Rank + dimension))));
                }
            }
            else
            {
                Assert.Empty(bounds);
            }

            // .NET Framework keeps the element type's method table in front of the elements of an array of references;
            // .NET Core dropped it before its first version.
            LayoutPart[] elementType = [.. layout.Parts.Where(p => p.Kind == LayoutPartKind.ElementType)];
            if (corpusCase.IsNetFramework && obj.Type.ElementType == ClrElementType.SZArray && obj.Type.ComponentType is { IsObjectReference: true, IsArray: false, MethodTable: not 0 } component)
            {
                LayoutPart part = Assert.Single(elementType);
                Assert.Equal(2L * pointerSize, part.Offset);
                Assert.Equal(component.MethodTable, PointerAt(bytes, pointerSize, part.Offset));
            }
            else if (!corpusCase.IsNetFramework)
            {
                Assert.Empty(elementType);
            }
        }
    }

    // object.h StringObject: the length, the characters, and a null character the runtime keeps after them.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_string_keeps_its_length_its_characters_and_a_null_character(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        int pointerSize = session.Runtime!.DataTarget.DataReader.PointerSize;
        ClrObject[] strings = [.. session.Runtime.Heap.EnumerateObjects().Where(o => o is { IsValid: true, Type.IsString: true }).Take(200)];
        Assert.NotEmpty(strings);

        foreach (ClrObject obj in strings)
        {
            ObjectLayout layout = Layout(session, obj);
            byte[] bytes = Convert.FromHexString(layout.Bytes!);
            string text = obj.AsString(int.MaxValue)!;
            long terminator = pointerSize + 4L + (2L * text.Length);
            (long, long, LayoutPartKind)[] expected =
            [
                (pointerSize, 4, LayoutPartKind.StringLength),
                .. text.Length > 0 ? [(pointerSize + 4L, 2L * text.Length, LayoutPartKind.Characters)] : (ReadOnlySpan<(long, long, LayoutPartKind)>)[],
                (terminator, 2, LayoutPartKind.Terminator),
            ];
            // Only a string shorter than the smallest object, such as the empty one, has padding after its terminator.
            Assert.Equal(expected, layout.Parts.Skip(pointerSize == 8 ? 3 : 2).Select(p => (p.Offset, p.Size, p.Kind)).Where(p => p.Kind != LayoutPartKind.Padding));
            Assert.True(layout.Parts[^1].Kind != LayoutPartKind.Padding || terminator + 2 + pointerSize < 3L * pointerSize, $"The string at 0x{obj.Address:x} is padded.");
            Assert.Equal(text.Length, Int32At(bytes, pointerSize, pointerSize));
            if (terminator + pointerSize + 2 <= bytes.Length)
            {
                Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan((int)(terminator + pointerSize))));
            }
        }
    }

    // The garbage collector rounds every object up to its heap's alignment: the next object starts that far after the
    // header slot, unless the room after it is an allocation context's unused end, which is never smaller than the
    // smallest object.
    [Theory]
    [MemberData(nameof(Cases))]
    public void The_next_object_starts_where_the_aligned_size_ends(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        int pointerSize = session.Runtime!.DataTarget.DataReader.PointerSize;
        long smallest = 3L * pointerSize;
        int exact = 0;
        foreach (ClrSegment segment in session.Runtime.Heap.Segments)
        {
            ClrObject previous = default;
            foreach (ClrObject obj in segment.EnumerateObjects())
            {
                if (previous.IsValid && obj.IsValid)
                {
                    long aligned = ObjectLayouts.Aligned((long)previous.Size, ObjectLayouts.Alignment(pointerSize, segment.Kind));
                    long distance = (long)(obj.Address - previous.Address);
                    Assert.True(
                        distance == aligned || distance >= aligned + smallest,
                        $"{previous.Type?.Name} at 0x{previous.Address:x} ({previous.Size} bytes, {segment.Kind}): the next object is {distance} bytes on, not {aligned}.");
                    exact += distance == aligned ? 1 : 0;
                }

                previous = obj;
            }
        }

        Assert.True(exact > 0);

        // The layout says the same of the objects whose size needs the rounding.
        foreach (ClrObject obj in session.Runtime.Heap.EnumerateObjects().Where(o => o.IsValid && o.Size % (ulong)pointerSize != 0).Take(50))
        {
            Assert.Equal(ObjectLayouts.Aligned((long)obj.Size, ObjectLayouts.Alignment(pointerSize, session.Runtime.Heap.GetSegmentByAddress(obj.Address)?.Kind)), Layout(session, obj).AlignedSize);
        }
    }

    private static ObjectLayout Layout(DumpSession session, ClrObject obj) =>
        ObjectReport.Read(session, obj.Address, new ObjectOptions { MaxElements = 1, MaxTextLength = 0 }, TestContext.Current.CancellationToken).Layout!;

    // The layout's bytes start at the header slot, a pointer before the object's address.
    private static int Int32At(byte[] bytes, int pointerSize, long offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan((int)(offset + pointerSize)));

    private static ulong PointerAt(byte[] bytes, int pointerSize, long offset) => pointerSize == 8
        ? BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan((int)(offset + pointerSize)))
        : BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)(offset + pointerSize)));
}
