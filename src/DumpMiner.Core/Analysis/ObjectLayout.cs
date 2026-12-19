// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// How an object lies in memory, byte by byte: from the header word in front of it to its last byte, part by part. An
/// offset counts from the object's address, where its method table pointer is, so the header's offsets are negative.
/// </summary>
public sealed record ObjectLayout
{
    /// <summary>The most bytes <see cref="Bytes"/> holds: the head of a larger object.</summary>
    public const int MaxBytes = 512;

    /// <summary>Bytes in a pointer of the dumped process: 8 on 64-bit, 4 on 32-bit.</summary>
    public required int PointerSize { get; init; }

    /// <summary>
    /// Whether the object is a boxed value type: a struct copied to the heap, whose fields follow the method table
    /// pointer as they do in the struct.
    /// </summary>
    public required bool Boxed { get; init; }

    /// <summary>Which bits of the header word the runtime gives its thin lock.</summary>
    public required HeaderWordLayout HeaderWord { get; init; }

    /// <summary>
    /// The parts in address order, from the header slot, at minus <see cref="PointerSize"/>, to the object's last byte:
    /// they leave no gap, and overlap only where an explicit layout puts fields at the same bytes.
    /// </summary>
    public required IReadOnlyList<LayoutPart> Parts { get; init; }

    /// <summary>
    /// The object's first bytes as the dump holds them, from its header slot, as two hexadecimal digits each: all of them,
    /// or the first <see cref="MaxBytes"/>. Null when the dump lacks them.
    /// </summary>
    public required string? Bytes { get; init; }

    /// <summary>
    /// For an array of structs, how each element's bytes lie, from the element's first byte: as the struct's lie wherever
    /// it is stored, with no header and no method table pointer of its own. Null for any other object, and when the
    /// elements' fields do not fit the array's component size.
    /// </summary>
    public required StructShape? Element { get; init; }

    /// <summary>
    /// Bytes the object takes on the heap: its size rounded up to the heap's alignment, a pointer's size on the small
    /// object heap and 8 bytes on the large and pinned object heaps. The next object, or free space, starts this many
    /// bytes after the header slot; only an array's or a string's size can need the rounding.
    /// </summary>
    public required long AlignedSize { get; init; }
}

/// <summary>One part of an object's bytes.</summary>
/// <param name="Offset">Where it starts, in bytes from the object's address; negative for the header.</param>
/// <param name="Size">How many bytes it takes.</param>
/// <param name="Kind">What the bytes hold.</param>
/// <param name="Field">For a field, its name, as the object's fields name it; null for other parts.</param>
/// <param name="Count">The number of elements, characters or array dimensions the part holds; null for other parts.</param>
public sealed record LayoutPart(long Offset, long Size, LayoutPartKind Kind, string? Field, long? Count);

/// <summary>What a part of an object's bytes holds. New kinds may be added; treat an unknown kind as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<LayoutPartKind>))]
public enum LayoutPartKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>On 64-bit, the lower half of the pointer-sized slot that holds the header word: unused.</summary>
    HeaderPadding,

    /// <summary>The 32-bit header word: the object's lock, hash code or sync block index, and flags.</summary>
    HeaderWord,

    /// <summary>The pointer to the type's method table: where the object's address points.</summary>
    MethodTable,

    /// <summary>A field: a value, a reference to another object, or a field of a struct held inline.</summary>
    Field,

    /// <summary>
    /// A field that holds a struct whose fields are not listed: its size is not known, so the part runs to the next part.
    /// </summary>
    UnlistedStruct,

    /// <summary>Bytes no field uses: padding that keeps the next field, or the next object, aligned.</summary>
    Padding,

    /// <summary>An array's length, its number of elements.</summary>
    ArrayLength,

    /// <summary>
    /// A multidimensional array's length of each dimension, then the lower bound of each, as 32-bit numbers; Count is
    /// the number of dimensions. A one-dimensional array whose lower bound may be other than 0 has them too.
    /// </summary>
    ArrayBounds,

    /// <summary>An array's elements, one after another; Count is how many.</summary>
    Elements,

    /// <summary>A string's length, its number of UTF-16 characters.</summary>
    StringLength,

    /// <summary>A string's UTF-16 characters; Count is how many.</summary>
    Characters,

    /// <summary>The null character the runtime keeps after a string's characters.</summary>
    Terminator,

    /// <summary>
    /// A pointer in front of an array's elements that holds the method table of its element type, as .NET Framework
    /// keeps in an array of references. Only a pointer whose value is that method table is named so.
    /// </summary>
    ElementType,
}

/// <summary>
/// Which bits of the header word hold a thin lock: the bits for the flags, the hash code and the sync block index are
/// the same in every version. New layouts may be added; treat an unknown layout as opaque.
/// </summary>
[JsonConverter(typeof(KebabCaseEnumConverter<HeaderWordLayout>))]
public enum HeaderWordLayout
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>.NET 7.0.11, 8.0 and later: the owner's managed thread ID in bits 0-15, the recursion level in bits 16-21.</summary>
    Wide,

    /// <summary>
    /// .NET Core 3.0 to .NET 7.0.10, and the .NET 8 previews: the thread ID in bits 0-9, the recursion level in bits
    /// 10-15.
    /// </summary>
    Narrow,

    /// <summary>.NET Framework and .NET Core up to 2.2: as <see cref="Narrow"/>, with an app domain index in bits 16-26.</summary>
    NarrowWithAppDomain,
}

/// <summary>Lays an object's bytes out in parts.</summary>
internal static class ObjectLayouts
{
    /// <summary>
    /// The layout of <paramref name="obj"/>; <paramref name="fields"/> and <paramref name="sizes"/> are its fields as
    /// <see cref="ObjectReader.Fields"/> lists them and their sizes; <paramref name="element"/> the shape of an array's
    /// struct elements.
    /// </summary>
    public static ObjectLayout Read(ClrRuntime runtime, ClrObject obj, ClrType type, IReadOnlyList<ObjectField>? fields, IReadOnlyList<int>? sizes, StructShape? element)
    {
        IDataReader memory = runtime.DataTarget.DataReader;
        int pointer = memory.PointerSize;
        long end = checked((long)obj.Size) - pointer;
        List<LayoutPart> parts = [.. Head(pointer)];
        if (type.IsString)
        {
            String(parts, memory, obj, pointer);
        }
        else if (type.IsArray)
        {
            Array(parts, memory, obj, type, pointer);
        }
        else if (fields is not null && sizes is not null)
        {
            Fields(parts, fields, sizes, end);
        }

        Close(parts, end);
        return new ObjectLayout
        {
            PointerSize = pointer,
            Boxed = type.IsValueType,
            HeaderWord = ObjectHeaders.HeaderWordLayoutOf(runtime.ClrInfo),
            Parts = parts,
            Bytes = Bytes(memory, obj.Address - (ulong)pointer, (int)Math.Min(end + pointer, ObjectLayout.MaxBytes)),
            Element = element,
            AlignedSize = Aligned(checked((long)obj.Size), Alignment(pointer, runtime.Heap.GetSegmentByAddress(obj.Address)?.Kind)),
        };
    }

    /// <summary>
    /// The heap's alignment for an object in a segment of <paramref name="kind"/>: the GC rounds a small object's size to
    /// a pointer's size (DATA_ALIGNMENT) and a large or pinned one's to 8 bytes (ALIGNCONST_LARGE), in gcpriv.h.
    /// </summary>
    internal static int Alignment(int pointer, GCSegmentKind? kind) => kind is GCSegmentKind.Large or GCSegmentKind.Pinned ? 8 : pointer;

    /// <summary><paramref name="size"/> rounded up to a multiple of <paramref name="alignment"/>, a power of 2.</summary>
    internal static long Aligned(long size, int alignment) => (size + alignment - 1) & ~(long)(alignment - 1);

    /// <summary>The header slot and the method table pointer, which every object starts with.</summary>
    internal static IEnumerable<LayoutPart> Head(int pointer)
    {
        if (pointer == 8)
        {
            yield return new LayoutPart(-8, 4, LayoutPartKind.HeaderPadding, null, null);
        }

        yield return new LayoutPart(-4, 4, LayoutPartKind.HeaderWord, null, null);
        yield return new LayoutPart(0, pointer, LayoutPartKind.MethodTable, null, null);
    }

    /// <summary>
    /// Adds the fields at their offsets, padding where no field is, and a struct whose fields are not listed as running
    /// to the next field.
    /// </summary>
    internal static void Fields(List<LayoutPart> parts, IReadOnlyList<ObjectField> fields, IReadOnlyList<int> sizes, long end)
    {
        (ObjectField Field, int Size)[] ordered = [.. fields.Zip(sizes).OrderBy(static f => f.First.Offset)];
        for (int i = 0; i < ordered.Length; i++)
        {
            (ObjectField field, int size) = ordered[i];
            Pad(parts, field.Offset);
            if (size > 0)
            {
                parts.Add(new LayoutPart(field.Offset, size, LayoutPartKind.Field, field.Name, null));
                continue;
            }

            long next = i + 1 < ordered.Length ? ordered[i + 1].Field.Offset : end;
            if (next > field.Offset)
            {
                parts.Add(new LayoutPart(field.Offset, next - field.Offset, LayoutPartKind.UnlistedStruct, field.Name, null));
            }
        }
    }

    /// <summary>A string: its length, its characters and the null character after them.</summary>
    private static void String(List<LayoutPart> parts, IDataReader memory, ClrObject obj, int pointer)
    {
        parts.Add(new LayoutPart(pointer, 4, LayoutPartKind.StringLength, null, null));
        if (memory.Read(obj.Address + (ulong)pointer, out int length) && length >= 0 && pointer + 4 + (2L * length) + 2 <= checked((long)obj.Size) - pointer)
        {
            if (length > 0)
            {
                parts.Add(new LayoutPart(pointer + 4, 2L * length, LayoutPartKind.Characters, null, length));
            }

            parts.Add(new LayoutPart(pointer + 4 + (2L * length), 2, LayoutPartKind.Terminator, null, null));
        }
    }

    /// <summary>
    /// An array: its length (with 4 bytes of padding on 64-bit), the bounds of a multidimensional array, the element
    /// type's method table where the runtime keeps one, and its elements where the runtime says they start.
    /// </summary>
    private static void Array(List<LayoutPart> parts, IDataReader memory, ClrObject obj, ClrType type, int pointer)
    {
        parts.Add(new LayoutPart(pointer, 4, LayoutPartKind.ArrayLength, null, null));
        ClrArray array = obj.AsArray();
        int length = array.Length;
        ulong first = ObjectReader.FirstElement(obj, type, length);
        if (first == 0)
        {
            return;
        }

        long start = (long)(first - obj.Address);
        long next = Bounds(parts, type.ElementType == ClrElementType.Array, array.Rank, pointer, start);
        if (start - next == pointer && type.ComponentType is { IsObjectReference: true, MethodTable: not 0 } element
            && memory.ReadPointer(obj.Address + (ulong)next) == element.MethodTable)
        {
            Pad(parts, next);
            parts.Add(new LayoutPart(next, pointer, LayoutPartKind.ElementType, null, null));
        }

        Pad(parts, start);
        parts.Add(new LayoutPart(start, (long)type.ComponentSize * length, LayoutPartKind.Elements, null, length));
    }

    /// <summary>
    /// Adds the bounds of an array that has them, after the length's pointer-sized slot: a length and a lower bound for
    /// each dimension, 4 bytes each. A multidimensional array has them, and so has a one-dimensional array whose lower
    /// bound may be other than 0 (<c>T[*]</c>), which the runtime tells from <c>T[]</c> by its element type ARRAY, not
    /// SZARRAY (<paramref name="hasBounds"/>). Returns where the part after them starts.
    /// </summary>
    internal static long Bounds(List<LayoutPart> parts, bool hasBounds, int rank, int pointer, long start)
    {
        long bounds = 2L * pointer;
        long size = 8L * rank;
        if (!hasBounds || rank < 1 || bounds + size > start)
        {
            return bounds;
        }

        Pad(parts, bounds);
        parts.Add(new LayoutPart(bounds, size, LayoutPartKind.ArrayBounds, null, rank));
        return bounds + size;
    }

    /// <summary>Padding from the end of the last part to <paramref name="offset"/>, when there is a gap.</summary>
    private static void Pad(List<LayoutPart> parts, long offset)
    {
        long last = parts.Count == 0 ? offset : parts.Max(static p => p.Offset + p.Size);
        if (offset > last)
        {
            parts.Add(new LayoutPart(last, offset - last, LayoutPartKind.Padding, null, null));
        }
    }

    /// <summary>Padding from the end of the last part to the object's end.</summary>
    internal static void Close(List<LayoutPart> parts, long end) => Pad(parts, end);

    private static string? Bytes(IDataReader memory, ulong start, int count)
    {
        byte[] buffer = new byte[count];
        return memory.Read(start, buffer) == count ? Convert.ToHexStringLower(buffer) : null;
    }
}
