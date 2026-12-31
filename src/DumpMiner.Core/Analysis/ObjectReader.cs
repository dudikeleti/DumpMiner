// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Reflection;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;
using ClrGeneration = Microsoft.Diagnostics.Runtime.Generation;

namespace DumpMiner.Analysis;

/// <summary>Reads the fields, elements and text of single heap objects for an <see cref="ObjectReport"/>.</summary>
/// <param name="heap">The heap the objects are in.</param>
/// <param name="signatures">The types of struct fields, and what the metadata declares them as where the runtime's data access library gives none.</param>
/// <param name="cancellationToken">Cancels reading the elements of a large array.</param>
internal sealed class ObjectReader(ClrHeap heap, FieldSignatures signatures, CancellationToken cancellationToken)
{
    /// <summary>How deep the fields of structs held inline are listed: a struct in a struct in a struct, and no deeper.</summary>
    internal const int MaxStructDepth = 3;

    /// <summary>The initial capacity of a list of elements, so that reading all of a huge array grows it as it goes.</summary>
    private const int MaxInitialElements = 4096;

    private readonly IDataReader _memory = heap.Runtime.DataTarget.DataReader;
    private readonly Dictionary<ClrType, EnumValues?> _enums = [];
    private readonly Dictionary<ClrType, bool> _definitions = [];
    private readonly Dictionary<ClrType, long> _extents = [];
    private readonly Dictionary<ClrElementType, ClrType?> _primitives = [];

    /// <summary>
    /// The object that starts at <paramref name="address"/>, its type and its segment; null when none does, as for an
    /// address inside an object, of a free block, or outside the managed heap.
    /// </summary>
    public static (ClrObject Object, ClrType Type, ClrSegment Segment)? At(ClrHeap heap, ulong address)
    {
        if (heap.GetSegmentByAddress(address) is not { } segment || !segment.ObjectRange.Contains(address))
        {
            return null;
        }

        // The object found by stepping from the one before the address must start at it. This comes first: asking for
        // the type of what is not an object hands the runtime's DAC an arbitrary pointer as a method table, which can
        // crash it.
        ulong previous = heap.FindPreviousObjectOnSegment(address, carefully: true);
        ulong start = previous == 0 ? segment.FirstObjectAddress : heap.FindNextObjectOnSegment(previous, carefully: true);
        if (start != address)
        {
            return null;
        }

        return heap.GetObject(address) is { IsValid: true, IsFree: false, Type: { } type } obj ? (obj, type, segment) : null;
    }

    /// <summary>The object or the free block that an address is in; null when it is in none.</summary>
    public static ClrObject? Around(ClrHeap heap, ulong address) =>
        heap.GetSegmentByAddress(address) is { } segment && heap.FindPreviousObjectOnSegment(address + 1) is { IsValid: true } found
            && address - found.Address < found.Size && FitsIn(segment, found)
            ? found
            : null;

    /// <summary>
    /// Whether what a walk of the heap found ends where the segment's objects do, or before. Where a dump lacks parts of the
    /// heap, words that some object left behind can look like an array of any length.
    /// </summary>
    public static bool FitsIn(ClrSegment segment, ClrObject found) => found.Size <= segment.ObjectRange.End - found.Address;

    /// <summary>The object's address, type, size and generation, as reports show them.</summary>
    public static HeapObject Describe(ClrObject obj, ClrType type, ClrSegment segment) =>
        new(Hex.Address(obj.Address), type.DisplayName ?? HeapGraph.UnknownType, checked((long)obj.Size), Generation(segment, obj.Address));

    /// <summary>The part of the heap the object at <paramref name="address"/> is in; null when the segment does not say.</summary>
    public static ObjectGeneration? Generation(ClrSegment segment, ulong address) => segment.GetGeneration(address) switch
    {
        ClrGeneration.Generation0 => ObjectGeneration.Gen0,
        ClrGeneration.Generation1 => ObjectGeneration.Gen1,
        ClrGeneration.Generation2 => ObjectGeneration.Gen2,
        ClrGeneration.Large => ObjectGeneration.Large,
        ClrGeneration.Pinned => ObjectGeneration.Pinned,
        ClrGeneration.Frozen => ObjectGeneration.Frozen,
        _ => null,
    };

    /// <summary>
    /// The text of a string object, up to <paramref name="maxLength"/> characters (0 for all). Only those characters are
    /// read, so a huge string costs no more than its first characters.
    /// </summary>
    public StringText Text(ClrObject obj, int maxLength)
    {
        // A string is its method table, its length as an int, then its characters.
        if (!_memory.Read(obj.Address + (ulong)_memory.PointerSize, out int length) || length < 0)
        {
            return new StringText(0, null, Truncated: false);
        }

        int count = maxLength == 0 ? length : Math.Min(length, maxLength);
        string? text = count == 0 ? string.Empty : obj.AsString(count);
        return text is null ? new StringText(length, null, Truncated: false) : new StringText(length, Sanitize(text), text.Length < length);
    }

    /// <summary>
    /// The fields of the object or struct at <paramref name="address"/>, those of structs held inline flattened, with
    /// their offsets from <paramref name="address"/>.
    /// </summary>
    /// <param name="type">The type of the object or struct.</param>
    /// <param name="address">The object's address, or the address of the struct's first field when <paramref name="interior"/>.</param>
    /// <param name="interior">Whether <paramref name="address"/> is a struct held inline rather than an object.</param>
    /// <param name="sizes">
    /// When set, gets the size in bytes of each field listed, in the same order: a pointer for a reference, the value's
    /// size for a value, <see cref="EmptyStruct"/> for a struct that has no fields, and 0 for any other struct whose
    /// fields are not listed.
    /// </param>
    /// <param name="structs">When set, gets each field that holds a struct whose fields are listed, before them.</param>
    public List<ObjectField> Fields(ClrType type, ulong address, bool interior, List<int>? sizes = null, List<InlineStruct>? structs = null)
    {
        List<ObjectField> fields = [];
        // An object's fields end where the object does; a struct's end is not known here.
        ulong limit = !interior && heap.GetObject(address) is { Size: > 0 and var size } ? address + size - (ulong)_memory.PointerSize : ulong.MaxValue;
        AddFields(fields, sizes, structs, type, address, interior, start: address, limit, prefix: string.Empty, depth: 0);
        return fields;
    }

    /// <summary>The size <see cref="Fields"/> gives a struct that has no fields, such as VoidTaskResult: it holds nothing.</summary>
    public const int EmptyStruct = -1;

    /// <summary>One element of an array, as <see cref="Elements"/> reads it.</summary>
    public ArrayElement Element(ClrObject obj, int index) => Elements(obj, new ObjectOptions { ElementOffset = index, MaxElements = 1 }).Items[0];

    /// <summary>
    /// Where the first of an array's <paramref name="length"/> elements is; 0 when there are none, or their size is not
    /// known. Element addresses are counted from it in 64 bits: ClrMD computes an element's offset as an int, which
    /// overflows 2 GB into an array.
    /// </summary>
    public static ulong FirstElement(ClrObject obj, ClrType arrayType, int length) =>
        length <= 0 || arrayType.ComponentSize <= 0 ? 0 : obj.Address + arrayType.ElementsOffset;

    /// <summary>The elements of an array from <see cref="ObjectOptions.ElementOffset"/> on.</summary>
    /// <param name="obj">The array.</param>
    /// <param name="options">Which elements to read.</param>
    public ArrayElements Elements(ClrObject obj, ObjectOptions options)
    {
        ClrArray array = obj.AsArray();
        ClrType arrayType = array.Type;
        int length = array.Length;
        ClrType? elementType = arrayType.ComponentType;
        ClrElementType kind = elementType?.ElementType ?? UnknownElementKind(arrayType);
        ListPage page = ListPage.Of(length, options.ElementOffset, options.MaxElements);

        // When the size of the elements is not known, every element reads as unreadable.
        ulong start = FirstElement(obj, arrayType, length);
        ulong componentSize = (ulong)arrayType.ComponentSize;
        bool located = start != 0;

        List<ArrayElement> items = new(Math.Min(page.Count, MaxInitialElements));
        for (int index = page.Skip; index < page.Skip + page.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong address = located ? start + (componentSize * (ulong)index) : 0;
            items.Add(Element(kind, elementType, index, address, checkTarget: elementType is null));
        }

        return new ArrayElements(elementType?.DisplayName, length, page.Skip, page.Truncated, items) { ElementMethodTable = MethodTableOf(elementType) };
    }

    /// <summary>
    /// How to read the elements of an array whose element type the dump does not describe: as references only when each
    /// element is a single pointer the garbage collector follows; anything else, such as a struct, is unreadable.
    /// </summary>
    private ClrElementType UnknownElementKind(ClrType arrayType) =>
        arrayType.ContainsPointers && arrayType.ComponentSize == _memory.PointerSize ? ClrElementType.Class : ClrElementType.Unknown;

    /// <param name="kind">What the element holds.</param>
    /// <param name="elementType">The array's element type; null when the dump does not describe it.</param>
    /// <param name="index">The element's index.</param>
    /// <param name="address">Where the element is; 0 when that is not known.</param>
    /// <param name="checkTarget">Whether to check that a reference points at the start of an object before reading its type.</param>
    private ArrayElement Element(ClrElementType kind, ClrType? elementType, int index, ulong address, bool checkTarget)
    {
        if (IsReference(kind))
        {
            ulong reference = address != 0 && _memory.ReadPointer(address, out ulong pointer) ? pointer : 0;
            ClrObject target = reference == 0 ? default
                : checkTarget ? At(heap, reference)?.Object ?? default
                : heap.GetObject(reference);
            (string? targetAddress, string? objectType) = Describe(target);
            return new ArrayElement { Index = index, Kind = ObjectValueKind.Reference, Value = null, EnumMember = null, Address = targetAddress, ObjectType = objectType, Fields = null, StructNote = null };
        }

        if (kind == ClrElementType.Struct && !(elementType?.IsEnum ?? false))
        {
            StructNote? note = elementType is null ? StructNote.TypeNotDescribed
                : elementType.Fields.Length == 0 ? FieldlessNote(elementType)
                : address == 0 ? StructNote.NotLocated
                : null;
            IReadOnlyList<ObjectField>? fields = note switch
            {
                null => Fields(elementType!, address, interior: true),
                StructNote.NoFields => [],
                _ => null,
            };
            return new ArrayElement { Index = index, Kind = ObjectValueKind.Struct, Value = null, EnumMember = null, Address = address == 0 ? null : Hex.Address(address), ObjectType = null, Fields = fields, StructNote = note };
        }

        (string? value, string? member) = address == 0 ? (null, null) : Value(kind, elementType, address);
        return new ArrayElement { Index = index, Kind = ObjectValueKind.Value, Value = value, EnumMember = member, Address = null, ObjectType = null, Fields = null, StructNote = null };
    }

    // declaredBy: for the fields of a struct held inline, the type that declares the field holding the struct, when the
    // object has another field of its name.
    // storedPrefix: prefix with the names of the struct fields as their metadata stores them.
    // limit: the address the type's fields end by, ulong.MaxValue when that is not known.
    private void AddFields(List<ObjectField> fields, List<int>? sizes, List<InlineStruct>? structs, ClrType type, ulong address, bool interior, ulong start, ulong limit, string prefix, int depth, string? declaredBy = null, string? storedPrefix = null)
    {
        storedPrefix ??= prefix;
        // Unless the type lays its fields out explicitly, they lie one after another: a field ends by the next one's start.
        ulong[] starts = (type.TypeAttributes & TypeAttributes.ExplicitLayout) != 0 ? [] : [.. type.Fields.Select(f => f.GetAddress(address, interior)).Order()];
        // A field can hide a base type's field of the same name; then both say which type declares them, and so do the
        // fields of a struct either holds. A struct has no base type, so only an object's own fields can.
        HashSet<string>? hidden = interior ? null : HiddenNames(type);
        foreach (ClrInstanceField field in type.Fields)
        {
            string fieldName = HeapGraph.FieldName(field);
            string name = prefix + fieldName;
            string storedName = storedPrefix + (field.Name ?? fieldName);
            string? stored = storedName == name ? null : storedName;
            string? declaringType = hidden?.Contains(fieldName) == true ? field.ContainingType?.DisplayName : declaredBy;
            ClrType? fieldType = TypeOf(field);
            ulong at = field.GetAddress(address, interior);
            int offset = (int)(at - start);
            string? token = Hex.Token(field.Token);
            if (IsReference(field))
            {
                // For a field of a generic type, or of a generic declared type, ClrMD names the declared type with the
                // type arguments or with placeholders depending on which types it has already met, so that name would
                // depend on what was read before: only other declared types are given. The referenced object's own
                // type is exact.
                ClrType? declared = field.ElementType == ClrElementType.GenericInstantiation || IsGeneric(field.ContainingType) || IsGeneric(fieldType) || FieldSignatures.LacksType(field) ? null : fieldType;
                (string? targetAddress, string? objectType) = Describe(field.ReadObject(address, interior));
                fields.Add(new ObjectField { Name = name, StoredName = stored, DeclaringType = declaringType, Type = declared?.DisplayName, TypeMethodTable = MethodTableOf(declared), Offset = offset, Token = token, Kind = ObjectValueKind.Reference, StructNote = null, Value = null, EnumMember = null, Address = targetAddress, ObjectType = objectType });
                sizes?.Add(_memory.PointerSize);
            }
            else if (field.ElementType == ClrElementType.Struct && !(fieldType?.IsEnum ?? false))
            {
                // A struct is listed as its fields; one nested too deep, of a type the dump does not describe, or without
                // fields appears whole, with why.
                // ClrMD's type for the field describes it only when it is not a generic definition laid out otherwise and its
                // fields fit the bytes the field has: the type it gives can be another instantiation than the field's.
                ulong room = RoomOf(at, starts, limit);
                bool described = fieldType is not null && !IsOtherLayout(fieldType) && (room == ulong.MaxValue || Extent(fieldType) <= (long)(room - at));
                if (!described && depth < MaxStructDepth && signatures.NullablePrimitive(field) is { } number && SizeOf(number) is var width && (room == ulong.MaxValue || room - at >= 2 * (ulong)width))
                {
                    // The flag is one byte, and the value lies at the next place aligned for it, which is as many bytes on as it takes.
                    structs?.Add(new InlineStruct { Name = name, StoredName = stored, DeclaringType = declaringType, Type = null, TypeMethodTable = null, TypeModule = null, Offset = offset, Token = token, Address = Hex.Address(at) });
                    foreach ((string part, ClrElementType kind, int into) in ((string, ClrElementType, int)[])[("hasValue", ClrElementType.Boolean, 0), ("value", number, width)])
                    {
                        ClrType? declared = Primitive(kind);
                        fields.Add(new ObjectField { Name = $"{name}.{part}", StoredName = stored is null ? null : $"{stored}.{part}", DeclaringType = declaringType, Type = declared?.DisplayName, TypeMethodTable = MethodTableOf(declared), Offset = offset + into, Token = Hex.Token(signatures.NullableFieldToken(part) ?? 0), Kind = ObjectValueKind.Value, StructNote = null, Value = Value(kind, null, at + (ulong)into).Value, EnumMember = null, Address = null, ObjectType = null });
                        sizes?.Add(SizeOf(kind));
                    }

                    continue;
                }

                StructNote? note = !described ? StructNote.TypeNotDescribed
                    : fieldType!.Fields.Length == 0 ? FieldlessNote(fieldType)
                    : depth >= MaxStructDepth ? StructNote.TooDeep
                    : null;
                if (note is null)
                {
                    ClrType? declared = IsGeneric(field.ContainingType) || IsGeneric(fieldType) ? null : fieldType;
                    structs?.Add(new InlineStruct { Name = name, StoredName = stored, DeclaringType = declaringType, Type = declared?.DisplayName, TypeMethodTable = MethodTableOf(declared), TypeModule = ClrMapping.FileName(fieldType!.Module?.Name), Offset = offset, Token = token, Address = Hex.Address(at) });
                    AddFields(fields, sizes, structs, fieldType!, at, interior: true, start, room, name + ".", depth + 1, declaringType, storedName + ".");
                }
                else
                {
                    // A type that does not describe the field is not given, nor is one that stands for several.
                    ClrType? declared = described && !FieldSignatures.IsShared(fieldType!) ? fieldType : null;
                    fields.Add(new ObjectField { Name = name, StoredName = stored, DeclaringType = declaringType, Type = declared?.DisplayName, TypeMethodTable = MethodTableOf(declared), Offset = offset, Token = token, Kind = ObjectValueKind.Struct, StructNote = note, Value = null, EnumMember = null, Address = null, ObjectType = null });
                    sizes?.Add(note == StructNote.NoFields ? EmptyStruct : 0);
                }
            }
            else
            {
                (string? value, string? member) = Value(field.ElementType, fieldType, at);
                string? typeName = field.ElementType == ClrElementType.ByRef ? ByRefName(fieldType) : fieldType?.DisplayName;
                fields.Add(new ObjectField { Name = name, StoredName = stored, DeclaringType = declaringType, Type = typeName, TypeMethodTable = MethodTableOf(fieldType), Offset = offset, Token = token, Kind = ObjectValueKind.Value, StructNote = null, Value = value, EnumMember = member, Address = null, ObjectType = null });
                sizes?.Add(SizeOf(ValueKind(field.ElementType, fieldType)));
            }
        }
    }

    /// <inheritdoc cref="FieldSignatures.TypeOf"/>
    public ClrType? TypeOf(ClrField field) => signatures.TypeOf(field);

    private ClrType? Primitive(ClrElementType kind)
    {
        if (!_primitives.TryGetValue(kind, out ClrType? type))
        {
            type = heap.Runtime.CoreLibrary?.GetTypeByName(kind switch
            {
                ClrElementType.Int8 => "System.SByte",
                ClrElementType.UInt8 => "System.Byte",
                ClrElementType.Float => "System.Single",
                ClrElementType.NativeInt => "System.IntPtr",
                ClrElementType.NativeUInt => "System.UIntPtr",
                _ => $"System.{kind}",
            });
            _primitives.Add(kind, type);
        }

        return type;
    }

    /// <summary>
    /// The type of a ref field, as C# writes it: <c>ref int</c> for Span&lt;int&gt;'s <c>_reference</c>, which ClrMD names
    /// as a pointer to its target, <c>System.Int32*</c>. A ref field is a managed pointer, which only a ref struct holds.
    /// </summary>
    private static string? ByRefName(ClrType? type) =>
        type?.ComponentType?.DisplayName is { } target ? $"ref {target}"
        : type?.DisplayName is { } name ? $"ref {name.TrimEnd('*', '&')}"
        : null;

    /// <summary>Where the field at <paramref name="at"/> ends by: the next field's start, or the limit after the last one.</summary>
    private static ulong RoomOf(ulong at, ulong[] starts, ulong limit)
    {
        foreach (ulong next in starts)
        {
            if (next > at)
            {
                return Math.Min(next, limit);
            }
        }

        return limit;
    }

    /// <summary>
    /// How many bytes a struct's fields span, from its first byte to the end of its last field, as its type lays them
    /// out. A struct it holds of a generic definition laid out otherwise counts one byte: that layout is not the field's.
    /// </summary>
    private long Extent(ClrType type)
    {
        if (_extents.TryGetValue(type, out long extent))
        {
            return extent;
        }

        // A type that holds itself, which only a wrong type can, ends where its fields start.
        _extents[type] = 0;
        foreach (ClrInstanceField field in type.Fields)
        {
            extent = Math.Max(extent, field.Offset + Extent(field));
        }

        _extents[type] = extent;
        return extent;
    }

    private long Extent(ClrInstanceField field) =>
        IsReference(field) ? _memory.PointerSize
        : field.ElementType == ClrElementType.Struct && TypeOf(field) is { IsEnum: false } inner ? (IsOtherLayout(inner) ? 1 : Extent(inner))
        : SizeOf(ValueKind(field.ElementType, field.Type));

    /// <summary>
    /// Whether ClrMD gives a struct field its type's generic definition, the method table the module maps the type's
    /// token to, laid out otherwise than the field's instantiation. It gives the definition when the runtime records only
    /// that for the field, as for a <c>Nullable&lt;NumberStyles&gt;</c> field of a closure or the <c>Vector64&lt;byte&gt;</c>
    /// halves of a <c>Vector128&lt;byte&gt;</c>. The definition lays a field of a type parameter out as a reference, so
    /// one with such a field, or with a struct laid out otherwise, does not give the instantiation's offsets and sizes;
    /// one whose fields all have types of their own, as <c>Vector64&lt;T&gt;</c>'s one <c>ulong</c>, gives every
    /// instantiation's, unless only the instantiation keeps the fields in the order declared.
    /// </summary>
    internal bool IsOtherLayout(ClrType type)
    {
        if (_definitions.TryGetValue(type, out bool other))
        {
            return other;
        }

        // A type that holds itself, which only a wrong type can, is laid out otherwise.
        _definitions[type] = true;
        other = type is { MethodTable: not 0, Module: { } module }
            && type.EnumerateGenericParameters().Any()
            && ModuleTypes.MethodTableOf(module, type.MetadataToken) == type.MethodTable
            && (type.Fields.Any(DependsOnTypeArguments) || IsReordered(type));
        _definitions[type] = other;
        return other;
    }

    /// <summary>
    /// Whether a generic definition's field lies otherwise in some instantiation: a type parameter, which ClrMD gives as a
    /// class without a method table, or a struct laid out otherwise. A reference, a primitive or a pointer has one size.
    /// </summary>
    private bool DependsOnTypeArguments(ClrInstanceField field) =>
        IsReference(field) ? field.ElementType == ClrElementType.Class && field.Type is not { MethodTable: not 0 }
        : field.ElementType == ClrElementType.Struct ? TypeOf(field) is not { MethodTable: not 0 } inner || (!inner.IsEnum && IsOtherLayout(inner))
        : field.ElementType is ClrElementType.Var or ClrElementType.MVar;

    /// <summary>
    /// Whether a generic definition's fields can stand in another order than an instantiation's. The runtime orders the
    /// fields of every definition as it sees fit, and those of an instantiation only when it holds references or its
    /// layout is declared automatic; any other keeps the order declared. The two are the same when each field starts
    /// where the one declared before it ends.
    /// </summary>
    private bool IsReordered(ClrType type)
    {
        if (type.ContainsPointers || (type.TypeAttributes & TypeAttributes.LayoutMask) == TypeAttributes.AutoLayout)
        {
            return false;
        }

        long end = 0;
        foreach (ClrInstanceField field in type.Fields.OrderBy(static f => f.Token))
        {
            if (field.Offset != end)
            {
                return true;
            }

            end += Extent(field);
        }

        return false;
    }

    /// <summary>
    /// Why a struct type that lists no fields shows none: it has none, or, without a method table, the runtime never
    /// described it, as for a type ClrMD knows only from metadata.
    /// </summary>
    // A type the dump does not describe counts as generic: nothing says it is not.
    internal static bool IsGeneric(ClrType? type) => type?.DisplayName?.Contains('<', StringComparison.Ordinal) != false;

    private static string? MethodTableOf(ClrType? type) => type is { MethodTable: not 0 and var methodTable } ? Hex.Address(methodTable) : null;

    private static StructNote FieldlessNote(ClrType type) => type.MethodTable == 0 ? StructNote.TypeNotDescribed : StructNote.NoFields;

    /// <summary>Names, as reports show them, that more than one of the type's fields has; null when there are none.</summary>
    private static HashSet<string>? HiddenNames(ClrType type)
    {
        HashSet<string> seen = [];
        HashSet<string>? hidden = null;
        foreach (ClrInstanceField field in type.Fields)
        {
            string name = HeapGraph.FieldName(field);
            if (!seen.Add(name))
            {
                (hidden ??= []).Add(name);
            }
        }

        return hidden;
    }

    /// <summary>Whether a field holds a reference, of a type that the process loaded or not.</summary>
    internal static bool IsReference(ClrField field) => IsReference(FieldSignatures.KindOf(field));

    internal static bool IsReference(ClrElementType kind) => kind is ClrElementType.Class or ClrElementType.String or ClrElementType.Object
        or ClrElementType.Array or ClrElementType.SZArray or ClrElementType.GenericInstantiation;

    private static (string? Address, string? ObjectType) Describe(ClrObject target) =>
        target.Address == 0 ? (null, null) : (Hex.Address(target.Address), target.Type?.DisplayName ?? HeapGraph.UnknownType);

    private (string? Value, string? EnumMember) Value(ClrElementType kind, ClrType? type, ulong address)
    {
        ClrElementType read = ValueKind(kind, type);
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        int size = SizeOf(read);
        return size > 0 && _memory.Read(address, bytes[..size]) == size ? Named(Format(read, bytes[..size]), type) : (null, null);
    }

    /// <summary>The value of declared type <paramref name="type"/>, or of kind <paramref name="kind"/>, at <paramref name="address"/>, as fields' values read.</summary>
    public (string? Value, string? EnumMember) ValueAt(ClrElementType kind, ClrType? type, ulong address) => Value(kind, type, address);

    /// <summary>
    /// A value of declared type <paramref name="type"/>, or of kind <paramref name="kind"/> when the dump does not
    /// describe the type, held in <paramref name="bytes"/>, as fields' values read; nulls when the bytes are too few.
    /// </summary>
    public (string? Value, string? EnumMember) Value(ClrElementType kind, ClrType? type, ReadOnlySpan<byte> bytes)
    {
        ClrElementType read = ValueKind(kind, type);
        int size = SizeOf(read);
        return size > 0 && bytes.Length >= size ? Named(Format(read, bytes[..size]), type) : (null, null);
    }

    private (string? Value, string? EnumMember) Named(string? value, ClrType? type) =>
        (value, value is not null && type is { IsEnum: true } && EnumOf(type) is { } values ? values.Members.GetValueOrDefault(value) : null);

    // ClrMD reports an enum as Int32 whatever its underlying type, which the enum's metadata gives when the dump has it.
    internal ClrElementType ValueKind(ClrElementType kind, ClrType? type) =>
        type is { IsEnum: true } && EnumOf(type) is { Kind: not ClrElementType.Unknown } values ? values.Kind : kind;

    /// <summary>The bytes a value field of kind <paramref name="kind"/> and declared type <paramref name="type"/> takes; 0 for a reference or a struct.</summary>
    internal int ValueSize(ClrElementType kind, ClrType? type) => SizeOf(ValueKind(kind, type));

    private int SizeOf(ClrElementType kind) => kind switch
    {
        ClrElementType.Boolean or ClrElementType.Int8 or ClrElementType.UInt8 => 1,
        ClrElementType.Char or ClrElementType.Int16 or ClrElementType.UInt16 => 2,
        ClrElementType.Int32 or ClrElementType.UInt32 or ClrElementType.Float => 4,
        ClrElementType.Int64 or ClrElementType.UInt64 or ClrElementType.Double => 8,
        ClrElementType.NativeInt or ClrElementType.NativeUInt or ClrElementType.Pointer or ClrElementType.FunctionPointer or ClrElementType.ByRef => _memory.PointerSize,
        _ => 0,
    };

    internal EnumValues? EnumOf(ClrType type)
    {
        if (!_enums.TryGetValue(type, out EnumValues? values))
        {
            values = type.AsEnum() is { } enumType ? EnumValues.Of(enumType) : null;
            _enums.Add(type, values);
        }

        return values;
    }

    private static string? Format(ClrElementType kind, ReadOnlySpan<byte> bytes) => kind switch
    {
        ClrElementType.Boolean => bytes[0] != 0 ? "true" : "false",
        ClrElementType.Char => Character((char)BinaryPrimitives.ReadUInt16LittleEndian(bytes)),
        ClrElementType.Int8 => ((sbyte)bytes[0]).ToString(CultureInfo.InvariantCulture),
        ClrElementType.UInt8 => bytes[0].ToString(CultureInfo.InvariantCulture),
        ClrElementType.Int16 => BinaryPrimitives.ReadInt16LittleEndian(bytes).ToString(CultureInfo.InvariantCulture),
        ClrElementType.UInt16 => BinaryPrimitives.ReadUInt16LittleEndian(bytes).ToString(CultureInfo.InvariantCulture),
        ClrElementType.Int32 => BinaryPrimitives.ReadInt32LittleEndian(bytes).ToString(CultureInfo.InvariantCulture),
        ClrElementType.UInt32 => BinaryPrimitives.ReadUInt32LittleEndian(bytes).ToString(CultureInfo.InvariantCulture),
        ClrElementType.Int64 => BinaryPrimitives.ReadInt64LittleEndian(bytes).ToString(CultureInfo.InvariantCulture),
        ClrElementType.UInt64 => BinaryPrimitives.ReadUInt64LittleEndian(bytes).ToString(CultureInfo.InvariantCulture),
        ClrElementType.Float => BinaryPrimitives.ReadSingleLittleEndian(bytes).ToString("R", CultureInfo.InvariantCulture),
        ClrElementType.Double => BinaryPrimitives.ReadDoubleLittleEndian(bytes).ToString("R", CultureInfo.InvariantCulture),
        ClrElementType.NativeInt or ClrElementType.NativeUInt or ClrElementType.Pointer or ClrElementType.FunctionPointer or ClrElementType.ByRef =>
            Hex.Address(bytes.Length == sizeof(uint) ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt64LittleEndian(bytes)),
        _ => null,
    };

    internal static string Character(char c) =>
        char.IsControl(c) || char.IsSurrogate(c) ? string.Create(CultureInfo.InvariantCulture, $"U+{(int)c:X4}") : c.ToString();

    /// <summary>The text with each half of a surrogate pair that has no other half replaced by U+FFFD.</summary>
    internal static string Sanitize(string text)
    {
        if (!text.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF'))
        {
            return text;
        }

        return string.Create(text.Length, text, static (span, text) =>
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    span[i] = c;
                    span[i + 1] = text[i + 1];
                    i++;
                }
                else
                {
                    span[i] = char.IsSurrogate(c) ? '\uFFFD' : c;
                }
            }
        });
    }

    /// <summary>An enum's underlying type and the name of each value, by its invariant text.</summary>
    internal sealed record EnumValues(ClrElementType Kind, Dictionary<string, string> Members)
    {
        public static EnumValues Of(ClrEnum type)
        {
            Dictionary<string, string> members = [];
            foreach ((string name, object? value) in type.EnumerateValues())
            {
                if (value is not null)
                {
                    members.TryAdd(Convert.ToString(value, CultureInfo.InvariantCulture)!, name);
                }
            }

            return new EnumValues(type.ElementType, members);
        }
    }
}
