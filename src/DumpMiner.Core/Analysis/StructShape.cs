// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// A struct's bytes as they lie wherever it is stored: its fields from its first byte, offset 0, with no header and no
/// method table pointer. A box puts these bytes after its method table pointer, an array puts one copy after another, and
/// an object or a struct that holds it in a field puts them at the field's offset.
/// </summary>
public sealed record StructShape
{
    /// <summary>The struct's type.</summary>
    public required string Type { get; init; }

    /// <summary>The method table of <see cref="Type"/>; null when the runtime has not loaded it.</summary>
    public required string? MethodTable { get; init; }

    /// <summary>
    /// The bytes the struct takes as an array element or as a field: its fields, and the padding after the last one that
    /// keeps the fields of the next copy aligned. Null when DumpMiner cannot tell it, as for a struct whose type sets its
    /// size or packing in a way the runtime does not record.
    /// </summary>
    public required long? Size { get; init; }

    /// <summary>Where <see cref="Size"/> comes from; null when it is null.</summary>
    public required StructSizeSource? SizeFrom { get; init; }

    /// <summary>
    /// The parts in offset order, from the struct's first byte: its fields, those of structs it holds flattened as
    /// <c>field.inner</c>, and the padding between them, and after the last one up to <see cref="Size"/> when it is known.
    /// Offsets count from the struct's first byte.
    /// </summary>
    public required IReadOnlyList<LayoutPart> Parts { get; init; }

    /// <summary>What each field of <see cref="Parts"/> holds, by its name.</summary>
    public required IReadOnlyList<StructField> Fields { get; init; }
}

/// <summary>A field of a struct, as the parts of its shape name it.</summary>
/// <param name="Name">Its name, as an object's fields name it: a field of a struct it holds inline is named after the field that holds that struct, then a dot.</param>
/// <param name="StoredName">Its name as its metadata stores it, as SOS prints it; null when that is its name.</param>
/// <param name="Type">Its declared type; null when the dump does not describe it.</param>
/// <param name="TypeMethodTable">The method table of its declared type, as SOS's <c>dumpvc</c> prints it in <c>MT</c>; null when the type is not described or the runtime has not loaded it.</param>
/// <param name="Kind">What it holds: a value, a reference, or a struct whose fields are not listed.</param>
/// <param name="StructNote">For a struct whose fields are not listed, why; null otherwise.</param>
public sealed record StructField(string Name, string? StoredName, string? Type, string? TypeMethodTable, ObjectValueKind Kind, StructNote? StructNote);

/// <summary>Where a struct's size comes from. New sources may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<StructSizeSource>))]
public enum StructSizeSource
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The component size of an array of the struct, which the runtime keeps in the array type's method table.</summary>
    ArrayElement,

    /// <summary>
    /// Its fields: the end of the last one, rounded up to the largest alignment a field needs, as the runtime lays a struct
    /// out, with the size and packing its metadata sets; checked against the size the runtime gives a boxed copy.
    /// </summary>
    Fields,
}

/// <summary>Lays a struct's bytes out, from its first byte.</summary>
internal sealed class StructShapes(ClrRuntime runtime, ObjectReader reader)
{
    private readonly int _pointer = runtime.DataTarget.DataReader.PointerSize;

    // Only 32-bit ARM aligns 8-byte fields to 8 on a 32-bit runtime (FEATURE_64BIT_ALIGNMENT); elsewhere no field needs
    // more than a pointer's alignment.
    private readonly int _maxAlignment = runtime.DataTarget.DataReader.Architecture == Architecture.Arm ? 8 : runtime.DataTarget.DataReader.PointerSize;

    private const int MaxMetadataBytes = 1 << 28;
    private readonly Dictionary<ClrType, (long? Size, int Alignment)> _sizes = [];
    private readonly Dictionary<ulong, MetadataReader?> _metadata = [];

    /// <summary>
    /// The shape of a value type, as it is wherever it is stored; null for a type that is not a struct the runtime laid
    /// out, such as a generic definition.
    /// </summary>
    public StructShape? OfType(ClrType type)
    {
        if (!type.IsValueType || type.MethodTable == 0 || reader.IsOtherLayout(type) || HasTypeParameterField(type))
        {
            return null;
        }

        (long? size, _) = SizeOf(type);
        // No struct is at offset 0 of the process: the fields' values read as unreadable, which a shape leaves out.
        return Shape(type, address: 0, size, size is null ? null : StructSizeSource.Fields);
    }

    /// <summary>The shape of an array's elements, read at its first element; null when they are not structs whose fields fit the component size.</summary>
    public StructShape? OfElements(ClrType arrayType, ulong firstElement)
    {
        if (firstElement == 0 || arrayType.ComponentType is not { ElementType: ClrElementType.Struct, IsEnum: false, MethodTable: not 0 } element || reader.IsOtherLayout(element))
        {
            return null;
        }

        StructShape shape = Shape(element, firstElement, arrayType.ComponentSize, StructSizeSource.ArrayElement);
        return shape.Parts.Any(p => p.Offset + p.Size > arrayType.ComponentSize) ? null : shape;
    }

    private StructShape Shape(ClrType type, ulong address, long? size, StructSizeSource? from)
    {
        List<int> sizes = [];
        List<ObjectField> fields = reader.Fields(type, address, interior: true, sizes);
        List<LayoutPart> parts = [];
        ObjectLayouts.Fields(parts, fields, sizes, size ?? fields.Zip(sizes).Select(static f => (long)f.First.Offset + Math.Max(f.Second, 0)).DefaultIfEmpty(0).Max());
        if (size is { } end)
        {
            ObjectLayouts.Close(parts, end);
        }

        return new StructShape
        {
            Type = type.Name ?? HeapGraph.UnknownType,
            MethodTable = Hex.Address(type.MethodTable),
            Size = size,
            SizeFrom = size is null ? null : from,
            Parts = parts,
            Fields = [.. fields.Select(static f => new StructField(f.Name, f.StoredName, f.Type, f.TypeMethodTable, f.Kind, f.StructNote))],
        };
    }

    /// <summary>
    /// A struct's size and the alignment it needs, as the runtime lays it out (methodtablebuilder.cpp): the end of its
    /// last field, or the size its metadata sets when larger, rounded up to the largest alignment of its fields, which its
    /// packing caps. The size is null where that does not give the size the runtime gave a boxed copy: the runtime lays
    /// some structs out otherwise, such as those it aligns to 16 bytes for vector instructions.
    /// </summary>
    internal (long? Size, int Alignment) SizeOf(ClrType type)
    {
        if (_sizes.TryGetValue(type, out (long? Size, int Alignment) cached))
        {
            return cached;
        }

        // A type that holds itself, which only a wrong type can, has no size.
        _sizes[type] = (null, 1);
        (int pack, int classSize) = LayoutOf(type);
        long end = 0;
        int alignment = 1;
        bool sized = true;
        foreach (ClrInstanceField field in type.Fields)
        {
            (long? size, int align) = FieldSize(field);
            if (size is null)
            {
                sized = false;
                break;
            }

            end = Math.Max(end, field.Offset + size.Value);
            alignment = Math.Max(alignment, pack > 0 ? Math.Min(align, pack) : align);
        }

        // A struct without fields takes one byte, so that two of them have different addresses.
        long? result = !sized ? null
            : type.Fields.Length == 0 ? Math.Max(1, classSize)
            : classSize > end ? (classSize % alignment == 0 ? classSize : null)
            : AlignUp(end, alignment);
        if (result is { } candidate && !FitsBox(type, candidate))
        {
            result = null;
        }

        _sizes[type] = (result, alignment);
        return (result, alignment);
    }

    private (long? Size, int Alignment) FieldSize(ClrInstanceField field)
    {
        if (ObjectReader.IsReference(field.ElementType))
        {
            return (_pointer, _pointer);
        }

        if (field.ElementType == ClrElementType.Struct && field.Type is { IsEnum: false } inner)
        {
            return reader.IsOtherLayout(inner) ? (null, 1) : SizeOf(inner);
        }

        int size = reader.ValueSize(field.ElementType, field.Type);
        return size == 0 ? (null, 1) : (size, Math.Min(size, _maxAlignment));
    }

    // The size the runtime gives a boxed copy of a struct of n bytes: the header slot, the method table pointer and the
    // struct rounded up to a pointer, at least 3 pointers (methodtablebuilder.cpp, gcinfo's min object size).
    private bool FitsBox(ClrType type, long size) => Math.Max(AlignUp(size, _pointer) + (2L * _pointer), 3L * _pointer) == type.StaticSize;

    // The packing and the size the metadata's ClassLayout row sets, 0 for none or when the dump lacks the metadata. Only a
    // type laid out sequentially or explicitly has one.
    private (int Pack, int Size) LayoutOf(ClrType type)
    {
        if ((type.TypeAttributes & TypeAttributes.LayoutMask) == TypeAttributes.AutoLayout || (type.MetadataToken >> 24) != 0x02 || type.Module is not { } module || MetadataOf(module) is not { } metadata)
        {
            return (0, 0);
        }

        try
        {
            TypeLayout layout = metadata.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle((int)(type.MetadataToken & 0xFFFFFF))).GetLayout();
            return (layout.PackingSize, layout.Size);
        }
        catch (BadImageFormatException)
        {
            return (0, 0);
        }
    }

    // The module's metadata as the dump holds it; null when it lacks it.
    private MetadataReader? MetadataOf(ClrModule module)
    {
        if (!_metadata.TryGetValue(module.Address, out MetadataReader? metadata))
        {
            byte[] image = module.MetadataLength is > 0 and <= MaxMetadataBytes && module.MetadataAddress != 0 ? new byte[module.MetadataLength] : [];
            metadata = image.Length > 0 && runtime.DataTarget.DataReader.Read(module.MetadataAddress, image) == image.Length && image.AsSpan().StartsWith("BSJB"u8)
                ? MetadataReaderProvider.FromMetadataImage(ImmutableCollectionsMarshal.AsImmutableArray(image)).GetMetadataReader()
                : null;
            _metadata[module.Address] = metadata;
        }

        return metadata;
    }

    // A generic definition's field of a type parameter, which only an instantiation lays out.
    private static bool HasTypeParameterField(ClrType type) => type.Fields.Any(static f => f.ElementType is ClrElementType.Var or ClrElementType.MVar);

    private static long AlignUp(long value, long alignment) => (value + alignment - 1) / alignment * alignment;
}
