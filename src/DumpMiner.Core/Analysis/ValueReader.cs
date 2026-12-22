// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Reads one value of every object of a heap: where a <see cref="ValuePath"/> leads in a type is worked out once for
/// each method table, so that reading it from millions of objects costs one or two reads of memory each.
/// </summary>
internal sealed class ValueReader
{
    private readonly ClrHeap _heap;
    private readonly IDataReader _memory;
    private readonly ulong _pointerSize;
    private readonly Dictionary<ulong, ClrInstanceField[]> _flags = [];
    private readonly Dictionary<ulong, DelegateLayout?> _delegates = [];

    public ValueReader(ClrHeap heap, CancellationToken cancellationToken)
    {
        _heap = heap;
        _memory = heap.Runtime.DataTarget.DataReader;
        _pointerSize = (ulong)_memory.PointerSize;
        Objects = new ObjectReader(heap, cancellationToken);
        Collections = new CollectionReader(heap);
    }

    public ObjectReader Objects { get; }

    public CollectionReader Collections { get; }

    /// <summary>Fields that flags of a disposed object are kept in, by the names programs give them.</summary>
    internal static readonly string[] DisposedFlags = ["_disposed", "disposed", "_isDisposed", "isDisposed", "m_disposed", "disposedValue", "_disposedValue", "IsDisposed", "Disposed"];

    /// <summary>The value the object at <paramref name="address"/> has at <paramref name="path"/>.</summary>
    public HeapValue Read(ulong address, ClrType type, CompiledPath path)
    {
        ulong at = address;
        ClrType current = type;
        FieldAccess access = path.In(type, this);
        while (true)
        {
            HeapValue value = Read(at, current, access, path);
            if (access.Rest is null || value.Form != ValueForm.Object && value.Form != ValueForm.Text)
            {
                path.Found |= value.Form != ValueForm.Absent;
                return value;
            }

            // The rest of the path is in the object the field references, whose own type says where.
            at = value.Address;
            if (_heap.GetObjectType(at) is not { } next)
            {
                return HeapValue.Unreadable;
            }

            current = next;
            access = path.In(next, access.Rest, this);
        }
    }

    private HeapValue Read(ulong address, ClrType type, FieldAccess access, CompiledPath path)
    {
        switch (access.Problem)
        {
            case ValueForm.Absent:
                return HeapValue.Absent;
            case ValueForm.Unreadable:
                return HeapValue.Unreadable;
        }

        if (access.IsObject)
        {
            return Compute(address, type, path.Path.Function ?? ComputedValue.Value);
        }

        foreach (int guard in access.HasValue)
        {
            if (!_memory.Read(address + (ulong)guard, out byte has))
            {
                return HeapValue.Unreadable;
            }

            if (has == 0)
            {
                return HeapValue.Null;
            }
        }

        ulong at = address + (ulong)access.Offset;
        if (access.Form != ValueForm.Object)
        {
            return ReadInline(at, access);
        }

        if (!_memory.ReadPointer(at, out ulong target))
        {
            return HeapValue.Unreadable;
        }

        if (target == 0)
        {
            return HeapValue.Null;
        }

        if (access.Rest is not null)
        {
            return new HeapValue(ValueForm.Object, Address: target);
        }

        return _heap.GetObjectType(target) is { } targetType ? Compute(target, targetType, path.Path.Function ?? ComputedValue.Value) : HeapValue.Unreadable;
    }

    /// <summary>A computed value of the object at <paramref name="address"/>.</summary>
    private HeapValue Compute(ulong address, ClrType type, ComputedValue function)
    {
        switch (function)
        {
            case ComputedValue.Value:
                return ValueOf(address, type);
            case ComputedValue.Size:
                return HeapValue.Of((long)_heap.GetObject(address, type).Size);
            case ComputedValue.Type:
                return new HeapValue(ValueForm.TypeName, type.MethodTable, Type: type);
            case ComputedValue.Length:
                return !type.IsString && !type.IsArray ? HeapValue.Absent
                    : _memory.Read(address + _pointerSize, out int length) && length >= 0 ? HeapValue.Of(length)
                    : HeapValue.Unreadable;
            case ComputedValue.Subscribers:
                if (!_delegates.TryGetValue(type.MethodTable, out DelegateLayout? layout))
                {
                    _delegates.Add(type.MethodTable, layout = ClrDelegates.Layout(type));
                }

                return layout is null ? HeapValue.Absent : HeapValue.Of(ClrDelegates.InvocationCount(_heap.GetObject(address, type), layout));
            case ComputedValue.Disposed:
                return Disposed(address, type);
            default:
                return Collections.Read(address, type, function);
        }
    }

    /// <summary>A string by its text, a box by the value in it, and any other object by itself.</summary>
    private HeapValue ValueOf(ulong address, ClrType type)
    {
        if (type.IsString)
        {
            return _memory.Read(address + _pointerSize, out int length) && length >= 0
                ? new HeapValue(ValueForm.Text, (uint)length, address)
                : HeapValue.Unreadable;
        }

        if ((type.IsValueType || type.IsPrimitive || type.IsEnum) && !type.IsArray && ValueAccess(type.ElementType, type, (int)_pointerSize) is { } boxed)
        {
            return ReadInline(address + _pointerSize, boxed with { Offset = 0 }) with { Boxed = type };
        }

        return new HeapValue(ValueForm.Object, Address: address, Type: type);
    }

    private HeapValue Disposed(ulong address, ClrType type)
    {
        if (!_flags.TryGetValue(type.MethodTable, out ClrInstanceField[]? flags))
        {
            flags = type.IsArray || type.IsString ? [] : [.. type.Fields.Where(static f =>
                f.ElementType is ClrElementType.Boolean or ClrElementType.Int32 && f.Type is not { IsEnum: true } && DisposedFlags.Contains(HeapGraph.FieldName(f.Name), StringComparer.Ordinal))];
            _flags.Add(type.MethodTable, flags);
        }

        if (flags.Length == 0)
        {
            return HeapValue.Absent;
        }

        bool any = false;
        Span<byte> number = stackalloc byte[sizeof(int)];
        foreach (ClrInstanceField flag in flags)
        {
            Span<byte> bytes = flag.ElementType == ClrElementType.Boolean ? number[..1] : number;
            if (_memory.Read(flag.GetAddress(address), bytes) != bytes.Length)
            {
                return HeapValue.Unreadable;
            }

            any |= bytes.ContainsAnyExcept((byte)0);
        }

        return HeapValue.Of(any);
    }

    private HeapValue ReadInline(ulong at, FieldAccess access)
    {
        Span<byte> bytes = stackalloc byte[16];
        bytes = bytes[..access.Size];
        if (access.Form == ValueForm.Struct)
        {
            return new HeapValue(ValueForm.Struct, Type: access.Type);
        }

        if (_memory.Read(at, bytes) != bytes.Length)
        {
            return HeapValue.Unreadable;
        }

        return access.Form switch
        {
            ValueForm.Boolean => HeapValue.Of(bytes[0] != 0),
            ValueForm.Integer => new HeapValue(ValueForm.Integer, (UInt128)Integer(bytes, access.Signed), Type: access.Type),
            ValueForm.DateTimeOffset => new HeapValue(
                ValueForm.DateTimeOffset,
                new UInt128(
                    (ushort)(access.SecondSize == 2 ? BinaryPrimitives.ReadInt16LittleEndian(bytes[access.Second..]) : BinaryPrimitives.ReadInt32LittleEndian(bytes[access.Second..])),
                    BinaryPrimitives.ReadUInt64LittleEndian(bytes[access.First..]) & 0x3FFF_FFFF_FFFF_FFFF)),
            // In memory: flags, high, then the low 64 bits. In a decimal's bits: low, middle, high, flags.
            ValueForm.Decimal => new HeapValue(
                ValueForm.Decimal,
                new UInt128(
                    (ulong)BinaryPrimitives.ReadUInt32LittleEndian(bytes) << 32 | BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]),
                    BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]))),
            ValueForm.Guid => new HeapValue(ValueForm.Guid, BinaryPrimitives.ReadUInt128LittleEndian(bytes)),
            _ => new HeapValue(access.Form, (UInt128)Integer(bytes, signed: false)),
        };
    }

    private static Int128 Integer(ReadOnlySpan<byte> bytes, bool signed) => (bytes.Length, signed) switch
    {
        (1, true) => (sbyte)bytes[0],
        (1, false) => bytes[0],
        (2, true) => BinaryPrimitives.ReadInt16LittleEndian(bytes),
        (2, false) => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
        (4, true) => BinaryPrimitives.ReadInt32LittleEndian(bytes),
        (4, false) => BinaryPrimitives.ReadUInt32LittleEndian(bytes),
        (_, true) => BinaryPrimitives.ReadInt64LittleEndian(bytes),
        _ => BinaryPrimitives.ReadUInt64LittleEndian(bytes),
    };

    /// <summary>
    /// Where <paramref name="fields"/> leads in an object of <paramref name="type"/>. A field that a derived type hides
    /// is the one <paramref name="seenAs"/> sees, as C# code that has the object as that type does.
    /// </summary>
    public FieldAccess Resolve(ClrType type, string fields, string? seenAs)
    {
        if (fields.Length == 0)
        {
            return FieldAccess.Object;
        }

        if (type.IsArray || type.IsString || type.IsFree)
        {
            return FieldAccess.Absent;
        }

        List<int> guards = [];
        ClrType holder = type;
        int offset = 0;
        bool interior = false;
        string rest = fields;
        while (true)
        {
            if (Match(holder, rest, interior ? null : seenAs) is not (var field, var after))
            {
                return FieldAccess.Absent;
            }

            offset += field.Offset + (interior ? 0 : (int)_pointerSize);
            if (ObjectReader.IsReference(field.ElementType) || IsUnloadedReference(field))
            {
                return new FieldAccess { Form = ValueForm.Object, Offset = offset, HasValue = [.. guards], Rest = after, Field = field };
            }

            ClrElementType kind = field.ElementType;
            ClrType? fieldType = field.Type;
            if (kind == ClrElementType.Struct && fieldType is not { IsEnum: true })
            {
                if (fieldType is null || (Objects.IsOtherLayout(fieldType) && !IsNullable(fieldType)))
                {
                    return FieldAccess.Unreadable;
                }

                if (IsNullable(fieldType))
                {
                    if (NullableParts(fieldType) is not (var has, var value))
                    {
                        return FieldAccess.Unreadable;
                    }

                    guards.Add(offset + has.Offset);
                    offset += value.Offset;
                    kind = value.ElementType;
                    fieldType = value.Type;
                }

                if (after is not null && kind == ClrElementType.Struct && fieldType is { IsEnum: false })
                {
                    (holder, rest, interior) = (fieldType, after, true);
                    continue;
                }
            }

            // A path that goes on after a value that has no fields leads nowhere.
            return after is not null ? FieldAccess.Absent
                : ValueAccess(kind, fieldType, offset) is { } access ? access with { HasValue = [.. guards], Field = field }
                : FieldAccess.Unreadable;
        }
    }

    private static bool IsNullable(ClrType type) => type.DisplayName?.StartsWith("System.Nullable<", StringComparison.Ordinal) == true;

    private static (ClrInstanceField Has, ClrInstanceField Value)? NullableParts(ClrType type) =>
        type.GetFieldByName("hasValue") is { } has && type.GetFieldByName("value") is { } value ? (has, value) : null;

    // ClrMD types a reference field whose type the runtime never loaded as System.Void, which no field can be.
    private static bool IsUnloadedReference(ClrInstanceField field) => field.Type is { DisplayName: "System.Void" };

    /// <summary>How to read a value of element type <paramref name="kind"/> at <paramref name="offset"/>; null when the dump does not say.</summary>
    private FieldAccess? ValueAccess(ClrElementType kind, ClrType? type, int offset)
    {
        kind = Objects.ValueKind(kind, type);
        ClrType? enumType = type is { IsEnum: true } ? type : null;
        return kind switch
        {
            ClrElementType.Boolean => Plain(ValueForm.Boolean, 1),
            ClrElementType.Char => Plain(ValueForm.Character, 2),
            ClrElementType.Float => Plain(ValueForm.Single, 4),
            ClrElementType.Double => Plain(ValueForm.Double, 8),
            ClrElementType.Int8 or ClrElementType.Int16 or ClrElementType.Int32 or ClrElementType.Int64 or ClrElementType.NativeInt => Whole(signed: true),
            ClrElementType.UInt8 or ClrElementType.UInt16 or ClrElementType.UInt32 or ClrElementType.UInt64 or ClrElementType.NativeUInt
                or ClrElementType.Pointer or ClrElementType.FunctionPointer or ClrElementType.ByRef => Whole(signed: false),
            ClrElementType.Struct when type is not null => type.DisplayName switch
            {
                "System.Guid" => Plain(ValueForm.Guid, 16),
                "System.Decimal" => Plain(ValueForm.Decimal, 16),
                "System.DateTime" => Plain(ValueForm.DateTime, 8),
                "System.TimeSpan" => Plain(ValueForm.Duration, 8),
                "System.TimeOnly" => Plain(ValueForm.TimeOfDay, 8),
                "System.DateOnly" => Plain(ValueForm.Date, 4),
                "System.DateTimeOffset" => OffsetTime(type),
                _ => new FieldAccess { Form = ValueForm.Struct, Offset = offset, Type = type },
            },
            _ => null,
        };

        FieldAccess Plain(ValueForm form, int size) => new() { Form = form, Offset = offset, Size = size };

        FieldAccess? Whole(bool signed) => Objects.ValueSize(kind, null) is > 0 and var size
            ? new FieldAccess { Form = ValueForm.Integer, Offset = offset, Size = size, Signed = signed, Type = enumType }
            : null;

        // Its two fields lie as the runtime chose.
        FieldAccess? OffsetTime(ClrType offsetTime)
        {
            ClrInstanceField? time = offsetTime.GetFieldByName("_dateTime") ?? offsetTime.GetFieldByName("m_dateTime");
            ClrInstanceField? minutes = offsetTime.GetFieldByName("_offsetMinutes") ?? offsetTime.GetFieldByName("m_offsetMinutes");
            return time is not null && minutes is not null && time.Offset is >= 0 and <= 8 && minutes.Offset is >= 0 and <= 12
                ? new FieldAccess
                {
                    Form = ValueForm.DateTimeOffset,
                    Offset = offset,
                    Size = 16,
                    First = time.Offset,
                    Second = minutes.Offset,
                    SecondSize = minutes.ElementType == ClrElementType.Int16 ? 2 : 4,
                }
                : null;
        }
    }

    /// <summary>
    /// The field <paramref name="path"/> starts with, and the rest of the path; null when there is none. A name can hold
    /// dots, as that of a property that implements an interface explicitly, so the longest field name wins.
    /// </summary>
    private static (ClrInstanceField Field, string? After)? Match(ClrType type, string path, string? seenAs)
    {
        for (int end = path.Length; end > 0; end = path.LastIndexOf('.', end - 1))
        {
            if (Named(type, path[..end], seenAs) is { } field)
            {
                return (field, end == path.Length ? null : path[(end + 1)..]);
            }
        }

        return null;
    }

    private static ClrInstanceField? Named(ClrType type, string name, string? seenAs)
    {
        ClrInstanceField[] named = [.. type.Fields.Where(f => HeapGraph.FieldName(f.Name) == name || f.Name == name)];
        if (named.Length < 2)
        {
            return named is [var only] ? only : null;
        }

        // From the object's type up: the first type that is, or is above, the one the query names and declares the field.
        bool seen = seenAs is null || !ClrMapping.IsOrDerivesFrom(type, seenAs);
        for (ClrType? declaring = type; declaring is not null; declaring = declaring.BaseType)
        {
            seen = seen || declaring.DisplayName == seenAs;
            if (seen && Array.Find(named, f => f.ContainingType?.MethodTable == declaring.MethodTable || f.ContainingType?.DisplayName == declaring.DisplayName) is { } field)
            {
                return field;
            }
        }

        return named[^1];
    }

    /// <summary>A path of a query, with where it leads in each type met so far.</summary>
    internal sealed class CompiledPath(ValuePath path, string? seenAs)
    {
        private readonly Dictionary<ulong, FieldAccess> _types = [];
        private readonly Dictionary<(ulong MethodTable, string Path), FieldAccess> _further = [];
        private ulong _lastType;
        private FieldAccess _last = FieldAccess.Absent;

        public ValuePath Path { get; } = path;

        /// <summary>Whether any object had the value.</summary>
        public bool Found { get; set; }

        /// <summary>A type the path led to by a reference and that has no field of the next name, and that name; for an error.</summary>
        public (ClrType Type, string Path)? Lost { get; private set; }

        public FieldAccess In(ClrType type, ValueReader reader)
        {
            if (type.MethodTable != _lastType)
            {
                if (!_types.TryGetValue(type.MethodTable, out FieldAccess? access))
                {
                    _types.Add(type.MethodTable, access = reader.Resolve(type, Path.Fields, seenAs));
                }

                (_lastType, _last) = (type.MethodTable, access);
            }

            return _last;
        }

        public FieldAccess In(ClrType type, string rest, ValueReader reader)
        {
            if (!_further.TryGetValue((type.MethodTable, rest), out FieldAccess? access))
            {
                _further.Add((type.MethodTable, rest), access = reader.Resolve(type, rest, seenAs: null));
                if (access.Problem == ValueForm.Absent)
                {
                    Lost = (type, rest);
                }
            }

            return access;
        }
    }

    /// <summary>Where a value lies in the objects of one type.</summary>
    internal sealed record FieldAccess
    {
        public static FieldAccess Absent { get; } = new() { Problem = ValueForm.Absent };

        public static FieldAccess Unreadable { get; } = new() { Problem = ValueForm.Unreadable };

        /// <summary>The object itself, for a computed value of it.</summary>
        public static FieldAccess Object { get; } = new() { IsObject = true };

        /// <summary><see cref="ValueForm.Absent"/> or <see cref="ValueForm.Unreadable"/> when there is nothing to read; otherwise <see cref="ValueForm.Null"/>.</summary>
        public ValueForm Problem { get; init; } = ValueForm.Null;

        public bool IsObject { get; init; }

        /// <summary>What the bytes hold; <see cref="ValueForm.Object"/> for any reference.</summary>
        public ValueForm Form { get; init; }

        /// <summary>From the object's address.</summary>
        public int Offset { get; init; }

        /// <summary>Where the flags of the nullable structs around the value are: when one is false, the value is null.</summary>
        public int[] HasValue { get; init; } = [];

        public int Size { get; init; }

        public bool Signed { get; init; }

        /// <summary>The enum of a whole number, or the struct.</summary>
        public ClrType? Type { get; init; }

        /// <summary>The field the path ends at, or the reference it goes on from.</summary>
        public ClrInstanceField? Field { get; init; }

        /// <summary>The path in the referenced object; null when it ends here.</summary>
        public string? Rest { get; init; }

        // Of a DateTimeOffset: where its time and its offset are in it.
        public int First { get; init; }

        public int Second { get; init; }

        public int SecondSize { get; init; }
    }
}
