// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The layout of arrays and strings at the byte level, checked against ClrMD and against the heap itself: the bounds a
/// multidimensional array keeps, where its elements start, a string's length, terminator and end, and the room each
/// object takes on the heap.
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
            long elementsStart = 2L * pointerSize;
            if (obj.Type!.ElementType == ClrElementType.Array)
            {
                LayoutPart part = Assert.Single(bounds);
                Assert.Equal((2L * pointerSize, 8L * array.Rank, (long?)array.Rank), (part.Offset, part.Size, (long?)part.Count));
                for (int dimension = 0; dimension < array.Rank; dimension++)
                {
                    Assert.Equal(array.GetLength(dimension), Int32At(bytes, pointerSize, part.Offset + (4 * dimension)));
                    Assert.Equal(array.GetLowerBound(dimension), Int32At(bytes, pointerSize, part.Offset + (4 * (array.Rank + dimension))));
                }

                elementsStart = part.Offset + part.Size;

                // One dimension with bounds: the runtime's T[*], which DumpMiner names so, not T[].
                if (array.Rank == 1)
                {
                    ObjectReport report = ObjectReport.Read(session, obj.Address, new ObjectOptions { MaxElements = 1, MaxTextLength = 0 }, TestContext.Current.CancellationToken);
                    Assert.EndsWith("[*]", report.Target!.Type, StringComparison.Ordinal);
                }
            }
            else
            {
                Assert.Empty(bounds);
            }

            // The elements follow at once, on .NET Framework as on .NET Core: PtrArray keeps no element type in front of
            // them (object.h). That is where the runtime's data access library says they start.
            if (array.Length > 0)
            {
                LayoutPart elements = Assert.Single(layout.Parts, p => p.Kind == LayoutPartKind.Elements);
                Assert.Equal(elementsStart, elements.Offset);
                Assert.Equal(obj.Type.GetArrayElementAddress(obj.Address, 0), obj.Address + (ulong)elements.Offset);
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
            Assert.Equal(expected, layout.Parts.Skip(pointerSize == 8 ? 3 : 2).Select(p => (p.Offset, p.Size, p.Kind)).Where(p => p.Kind != LayoutPartKind.Padding));

            // After the terminator, padding only up to the smallest object (3 pointers, the header slot's included), such
            // as the empty string's; and on 64-bit .NET Framework, as on .NET Core up to 2.2, the 4 bytes that rounding the
            // fixed part up to 8 adds to every string (StringObject::GetSize: ObjSizeOf(StringObject) + sizeof(WCHAR) +
            // length * sizeof(WCHAR)). The object's size counts its header slot, a pointer before its address.
            long tail = corpusCase.IsNetFramework && pointerSize == 8 ? 4 : 0;
            long end = Math.Max(terminator + 2 + tail, 2L * pointerSize);
            Assert.Equal(end, layout.Parts[^1].Offset + layout.Parts[^1].Size);
            Assert.Equal(end, (long)obj.Size - pointerSize);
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
                        $"{previous.Type?.DisplayName} at 0x{previous.Address:x} ({previous.Size} bytes, {segment.Kind}): the next object is {distance} bytes on, not {aligned}.");
                    exact += distance == aligned ? 1 : 0;
                }

                previous = obj;
            }
        }

        Assert.True(exact > 0);

        // The layout says the same of the objects whose size needs the rounding.
        foreach (ClrObject obj in session.Runtime.Heap.EnumerateObjects().Where(o => o is { IsValid: true, IsFree: false } && o.Size % (ulong)pointerSize != 0).Take(50))
        {
            Assert.Equal(ObjectLayouts.Aligned((long)obj.Size, ObjectLayouts.Alignment(pointerSize, session.Runtime.Heap.GetSegmentByAddress(obj.Address)?.Kind)), Layout(session, obj).AlignedSize);
        }
    }

    private static ObjectLayout Layout(DumpSession session, ClrObject obj) =>
        ObjectReport.Read(session, obj.Address, new ObjectOptions { MaxElements = 1, MaxTextLength = 0 }, TestContext.Current.CancellationToken).Layout!;

    // The layout's bytes start at the header slot, a pointer before the object's address.
    private static int Int32At(byte[] bytes, int pointerSize, long offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan((int)(offset + pointerSize)));
}
