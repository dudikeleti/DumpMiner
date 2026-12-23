// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Reads one value of every object of a heap: where a <see cref="ValuePath"/> leads in a type is worked out once for
/// each method table, so that reading it from millions of objects costs one or two reads of memory each.
/// </summary>
internal sealed class ValueReader
{
    private const int MaxStructDepth = 3;

    private readonly ClrHeap _heap;
    private readonly IDataReader _memory;
    private readonly ulong _pointerSize;
    private readonly Dictionary<ulong, ClrInstanceField[]> _flags = [];
    private readonly Dictionary<ulong, DelegateLayout?> _delegates = [];
    private readonly FieldSignatures _signatures;

    /// <param name="session">The open dump, whose runtime has a heap; it stays open while the reader is used.</param>
    /// <param name="cancellationToken">Cancels the reads that follow others.</param>
    public ValueReader(DumpSession session, CancellationToken cancellationToken)
    {
        _heap = session.Runtime!.Heap;
        _memory = _heap.Runtime.DataTarget.DataReader;
        _pointerSize = (ulong)_memory.PointerSize;
        _signatures = new FieldSignatures(session);
        Objects = new ObjectReader(_heap, _signatures, cancellationToken);
        Collections = new CollectionReader(_heap);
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
        CompiledPath.Lead lead = path.In(type, this);
        FieldAccess access = lead.Access;
        while (true)
        {
            HeapValue value = Read(at, current, access, path);
            if (access.Rest is null || value.Form != ValueForm.Object && value.Form != ValueForm.Text)
            {
                path.Note(lead, access, value);
                return value;
            }

            // The rest of the path is in the object the field references, whose own type says where.
            at = value.Address;
            if (_heap.GetObjectType(at) is not { } next)
            {
                return HeapValue.Unreadable;
            }

            current = next;
            FieldAccess held = access;
            access = path.In(next, access.Rest, this);
            path.Entered(held, access);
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

        // What a field holds in the object itself is no object to compute from.
        if (access.Form != ValueForm.Object && path.Path.Function is not (null or ComputedValue.Value))
        {
            return HeapValue.Absent;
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
    /// is the one <paramref name="seenAs"/> sees, as C# code that has the object as that type does. When it leads
    /// nowhere past a field of the object, the access says why.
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
                return !interior ? FieldAccess.Absent : FieldAccess.Nowhere($"{fields[..^(rest.Length + 1)]} is a struct of type {holder.DisplayName ?? HeapGraph.UnknownType}, which has no {rest}. {FieldsOf(holder, rest)}");
            }

            offset += field.Offset + (interior ? 0 : (int)_pointerSize);
            if (ObjectReader.IsReference(field.ElementType) || IsUnloadedReference(field))
            {
                return new FieldAccess { Form = ValueForm.Object, Offset = offset, HasValue = [.. guards], Rest = after, Field = field, HoldsAnyType = HoldsAnyType(field.Type) };
            }

            ClrElementType kind = field.ElementType;
            ClrType? fieldType = Objects.TypeOf(field);
            if (kind == ClrElementType.Struct && (fieldType is null or { MethodTable: 0 } || Objects.IsOtherLayout(fieldType)) && _signatures.NullablePrimitive(field) is { } primitive)
            {
                // The flag is one byte, and the value lies at the next place aligned for it, which is as many bytes on as it takes.
                guards.Add(offset);
                offset += Objects.ValueSize(primitive, null);
                (kind, fieldType) = (primitive, null);
            }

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
                    fieldType = Objects.TypeOf(value);
                }

                if (after is not null && kind == ClrElementType.Struct && fieldType is { IsEnum: false })
                {
                    (holder, rest, interior) = (fieldType, after, true);
                    continue;
                }
            }

            FieldAccess? held = ValueAccess(kind, fieldType, offset);
            return after is not null ? FieldAccess.Nowhere($"{fields[..^(after.Length + 1)]} holds a value{KindOf(held)}, which has no fields.")
                : held is not null ? held with { HasValue = [.. guards], Field = field }
                : FieldAccess.Unreadable;
        }
    }

    /// <summary>
    /// What a query can read of an object of <paramref name="type"/> itself, in the order of its fields. Of a struct held
    /// inline that has fields with names of their own, those are given in its place; a nullable one comes before them, as
    /// what can be null.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="seenAs">As for <see cref="Resolve"/>.</param>
    public IEnumerable<FieldPath> Paths(ClrType type, string? seenAs) =>
        type is { IsArray: false, IsString: false } ? Paths(type, type, seenAs, within: string.Empty, nullable: null, depth: 0) : [];

    private IEnumerable<FieldPath> Paths(ClrType type, ClrType holder, string? seenAs, string within, FieldPath? nullable, int depth)
    {
        foreach (string name in holder.Fields.Select(static f => HeapGraph.FieldName(f.Name)).Distinct(StringComparer.Ordinal))
        {
            FieldAccess access = Resolve(type, within + name, seenAs);
            if (access.Problem == ValueForm.Absent)
            {
                continue;
            }

            var field = new FieldPath(within + name, access, nullable);
            ClrType? inner = access is { Form: ValueForm.Struct, Type.Fields.Length: > 0 } && depth < MaxStructDepth ? access.Type : null;
            bool canBeNull = access.HasValue.Length > (nullable?.Access.HasValue.Length ?? 0);
            if (inner is null || canBeNull)
            {
                yield return field;
            }

            foreach (FieldPath held in inner is null ? [] : Paths(type, inner, seenAs, field.Path + ".", canBeNull ? field : nullable, depth + 1))
            {
                yield return held;
            }
        }
    }

    /// <summary>A field of an object, or of a struct inside it.</summary>
    /// <param name="Path">Its name in a query.</param>
    /// <param name="Access">Where it is.</param>
    /// <param name="Nullable">The nullable struct that it is there with; null when it always is.</param>
    public sealed record FieldPath(string Path, FieldAccess Access, FieldPath? Nullable);

    // An interface is abstract too.
    private static bool HoldsAnyType(ClrType? declared) => declared is not null && (declared.TypeAttributes.HasFlag(TypeAttributes.Abstract) || declared.DisplayName == "System.Object");

    private static string? KindOf(FieldAccess? held) => held is null ? null : $" ({AnalysisJsonContext.Wire(ValueWriter.KindOf(held.Form))})";

    /// <summary>The names of a type's fields as a sentence, for a message about a name it does not have.</summary>
    internal static string? FieldsOf(ClrType? type, string asked) => type switch
    {
        null => null,
        { IsString: true } => "A string has value(), its text, and length().",
        { IsArray: true } => "An array has length() and, when it holds objects or structs, count().",
        { Fields.Length: 0 } => "It has no fields.",
        _ => $"{type.DisplayName} has {NameChoices.Of(asked, [.. type.Fields.Select(static f => HeapGraph.FieldName(f.Name)).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase)])}.",
    };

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
        private readonly Dictionary<ulong, Lead> _types = [];
        private readonly Dictionary<(ulong MethodTable, string Path), FieldAccess> _further = [];
        private ulong _lastType;
        private Lead? _last;

        public ValuePath Path { get; } = path;

        /// <summary>Whether any object had the value, be it null.</summary>
        public bool Found { get; private set; }

        /// <summary>
        /// Whether the objects read show that the path names nothing: it leads nowhere from any of them. A null on the way
        /// says nothing about the names after it, unless another object of the type went on from there and found none.
        /// </summary>
        public bool IsMisnamed => !Found && !_types.Values.Any(static l => l is { Stopped: true, Why: null });

        /// <summary>
        /// Whether the path went on into an object that has none of its next field, through a field that can hold an object
        /// of any type: which type that is, and so which fields it has, differs from program to program.
        /// </summary>
        public bool DependsOnProgram { get; private set; }

        /// <summary>Why the path leads nowhere past the first of its fields, as a sentence; null when no object has that one.</summary>
        public string? Why => _types.Values.Select(static l => l.Why).FirstOrDefault(static w => w is not null);

        public Lead In(ClrType type, ValueReader reader)
        {
            if (_last is null || type.MethodTable != _lastType)
            {
                if (!_types.TryGetValue(type.MethodTable, out Lead? lead))
                {
                    _types.Add(type.MethodTable, lead = new Lead(reader.Resolve(type, Path.Fields, seenAs)));
                }

                (_lastType, _last) = (type.MethodTable, lead);
            }

            return _last;
        }

        public FieldAccess In(ClrType type, string rest, ValueReader reader)
        {
            if (!_further.TryGetValue((type.MethodTable, rest), out FieldAccess? access))
            {
                access = reader.Resolve(type, rest, seenAs: null);
                if (access is { Problem: ValueForm.Absent, Why: null })
                {
                    access = FieldAccess.Nowhere($"{Path.Fields[..^(rest.Length + 1)]} leads to an object of type {type.DisplayName ?? HeapGraph.UnknownType}, which has no {rest}. {FieldsOf(type, rest)}");
                }

                _further.Add((type.MethodTable, rest), access);
            }

            return access;
        }

        /// <summary>Keeps what going on from a field told: <paramref name="access"/> is where the path leads in the object that <paramref name="field"/> holds.</summary>
        public void Entered(FieldAccess field, FieldAccess access) => DependsOnProgram |= field.HoldsAnyType && access.Problem == ValueForm.Absent;

        /// <summary>Keeps what reading the value of an object told of the path's names.</summary>
        /// <param name="lead">Where the path leads from the object's type.</param>
        /// <param name="access">Where the path led in the object it ended or stopped at.</param>
        /// <param name="value">What was read there.</param>
        public void Note(Lead lead, FieldAccess access, HeapValue value)
        {
            if (Found)
            {
                return;
            }

            ComputedValue? function = Path.Function is ComputedValue.Value ? null : Path.Function;
            if (value.Form == ValueForm.Absent)
            {
                lead.Why ??= access.Why ?? (Path.Fields.Length == 0 || access.Problem == ValueForm.Absent ? null : DoesNotApply(function!.Value, access));
            }
            else if (access.Rest is not null || (function is not null && value.Form is ValueForm.Null or ValueForm.Unreadable))
            {
                lead.Stopped = true;
            }
            else
            {
                Found = true;
            }
        }

        private string DoesNotApply(ComputedValue function, FieldAccess access) => access.Form == ValueForm.Object
            ? $"{Path.Fields} references no object that has {ValuePath.NameOf(function)}."
            : $"{Path.Fields} holds a value{KindOf(access)}, which has no {ValuePath.NameOf(function)}: that is of an object.";

        /// <summary>Where the path leads from the objects of one type, and what reading them told.</summary>
        internal sealed class Lead(FieldAccess access)
        {
            public FieldAccess Access { get; } = access;

            /// <summary>Whether a null, or a value the dump lacks, ended the path before its last name in some object.</summary>
            public bool Stopped { get; set; }

            /// <summary>Why the path leads nowhere from some object, past the first of its fields.</summary>
            public string? Why { get; set; } = access.Why;
        }
    }

    /// <summary>Where a value lies in the objects of one type.</summary>
    internal sealed record FieldAccess
    {
        public static FieldAccess Absent { get; } = new() { Problem = ValueForm.Absent };

        public static FieldAccess Unreadable { get; } = new() { Problem = ValueForm.Unreadable };

        /// <summary>An absent value whose path leads to a field, and nowhere from there: <paramref name="why"/>, as a sentence.</summary>
        public static FieldAccess Nowhere(string why) => new() { Problem = ValueForm.Absent, Why = why };

        /// <summary>The object itself, for a computed value of it.</summary>
        public static FieldAccess Object { get; } = new() { IsObject = true };

        /// <summary><see cref="ValueForm.Absent"/> or <see cref="ValueForm.Unreadable"/> when there is nothing to read; otherwise <see cref="ValueForm.Null"/>.</summary>
        public ValueForm Problem { get; init; } = ValueForm.Null;

        public string? Why { get; private init; }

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

        /// <summary>Whether the field, a reference, is declared as an interface, an abstract class or object, so that the type of the object it holds is up to the program.</summary>
        public bool HoldsAnyType { get; init; }

        // Of a DateTimeOffset: where its time and its offset are in it.
        public int First { get; init; }

        public int Second { get; init; }

        public int SecondSize { get; init; }
    }
}
