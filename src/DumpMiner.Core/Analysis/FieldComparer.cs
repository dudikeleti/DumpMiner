// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Compares the objects of a type by one field: which of the live ones are without a value in it, and what sets those apart
/// from the others. The objects of every field asked about are found in one pass over the marked heap.
/// </summary>
internal sealed class FieldComparer : IDisposable
{
    // Most objects whose other fields are all read, and most reads of them. What is found is counted over every object.
    private const int MaxSampled = 100_000;
    private const int MinSampled = 10_000;
    private const int MaxRead = 5_000_000;

    private const int MaxTextLength = 200;
    private const int CancellationInterval = 1 << 12;

    private readonly ClrHeap _heap;
    private readonly IDataReader _memory;
    private readonly ValueReader _reader;
    private readonly ValueKeys _keys;
    private readonly ValueWriter _writer;
    private readonly CancellationToken _cancellationToken;

    public FieldComparer(DumpSession session, CancellationToken cancellationToken)
    {
        _heap = session.Runtime!.Heap;
        _memory = _heap.Runtime.DataTarget.DataReader;
        _reader = new ValueReader(session, cancellationToken);
        _keys = new ValueKeys(_memory);
        _writer = new ValueWriter(_heap, _reader.Objects, MaxTextLength, withholdText: false);
        _cancellationToken = cancellationToken;
    }

    /// <summary>
    /// Which objects to compare by the field that a null or a zero came from: those of the type of the object that held it,
    /// or, when the dump does not show that object, those of the class that the code declares it as, else all that have the
    /// field. Null when the field cannot be named in them.
    /// </summary>
    public ComparedField? FieldOf(MissingField place, MissingValue missing)
    {
        ClrType? type = place.Holder is { } holder ? _heap.GetObjectType(holder) : place.Declaring;
        bool derived = place.Holder is null;
        if (type?.DisplayName is null)
        {
            return null;
        }

        // Which instantiation of a generic type to compare is known when its objects are found.
        return (derived && ObjectReader.IsGeneric(type)) || Leads(type, place.Path, place.Token) ? new ComparedField(type, derived, derived ? place.As : null, place.Path, place.Token, missing) : null;
    }

    // Whether the path, which a query names the field by, leads to it: a type can have a field of the same name as one of its base type.
    private bool Leads(ClrType type, string path, int token) =>
        _reader.Resolve(type, path, type.DisplayName) is { Problem: ValueForm.Null, Field: { } field } && field.Token == token;

    /// <summary>Finds the live objects of each of the fields, and those the code used, and reads the field of each.</summary>
    public void Count(HeapGraph graph, IReadOnlyList<ComparedField> fields)
    {
        Dictionary<ulong, (ClrType Type, ComparedField[] Fields)?> wanted = [];
        int seen = 0;
        foreach (ulong address in graph.Marks.Reached())
        {
            if (++seen % CancellationInterval == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            if (!_memory.ReadPointer(address, out ulong methodTable))
            {
                continue;
            }

            if (!wanted.TryGetValue(methodTable, out (ClrType Type, ComparedField[] Fields)? of))
            {
                of = _heap.GetObjectType(address) is { } type && fields.Where(f => f.Has(type)).ToArray() is { Length: > 0 } having ? (type, having) : null;
                wanted.Add(methodTable, of);
            }

            if (of is (var objectType, var compared))
            {
                foreach (ComparedField field in compared)
                {
                    field.Add(address, StateOf(address, objectType, field));
                }
            }
        }

        // What the code used can be dead by the time of the dump.
        foreach (ComparedField field in fields)
        {
            foreach (ulong address in field.Used.Where(u => !graph.IsLive(u)))
            {
                if (_heap.GetObjectType(address) is { } type)
                {
                    field.Add(address, StateOf(address, type, field));
                }
            }
        }

        // Of all the types that have a field, objects of one alone may be there.
        foreach (ComparedField field in fields.Where(static f => f.Derived))
        {
            ClrType[] types = [.. wanted.Values.Where(w => w?.Fields.Contains(field) == true).Select(static w => w!.Value.Type)];
            if (types.Length > 0 && Array.TrueForAll(types, t => t.DisplayName == types[0].DisplayName) && Leads(types[0], field.Path, field.Token))
            {
                field.Narrow(types[0], derived: false);
            }
            else if (types.Length > 0 && field.As is { } name && ClassOf(types[0], name) is { } declared && Leads(declared, field.Path, field.Token))
            {
                field.Narrow(declared, derived: true);
            }
        }
    }

    private static ClrType? ClassOf(ClrType type, string name)
    {
        ClrType? of = type;
        while (of is not null && of.DisplayName != name)
        {
            of = of.BaseType;
        }

        return of;
    }

    /// <summary>What nearly all of the objects without a value in the field share, and hardly any of the others.</summary>
    public IReadOnlyList<SharedTrait> TraitsOf(ComparedField field)
    {
        ValueReader.FieldPath[] others = OthersOf(field);
        (ulong Address, ClrType Type)[] objects = Sample(field, Math.Clamp(MaxRead / Math.Max(1, others.Length), MinSampled, MaxSampled), out bool[] missing);
        var finder = new TraitFinder(missing);
        Dictionary<(int Field, TraitKind Kind), int> examples = [];
        foreach (TraitColumn column in Columns(field, others, objects))
        {
            if (finder.Add(column) is { } code)
            {
                examples.Add((column.Field, column.Kind), Array.IndexOf(column.Codes, code));
            }
        }

        return [.. finder.Find().Select(t => Measure(field, others[t.Field].Path, t.Kind, objects[examples[(t.Field, t.Kind)]])).OfType<SharedTrait>()];
    }

    /// <summary>The fields to look for something shared in: all but the one compared by, and what is in it.</summary>
    internal ValueReader.FieldPath[] OthersOf(ComparedField field) => [.. _reader.Paths(field.Type, field.Name)
        .Where(p => p.Access.Problem != ValueForm.Unreadable && p.Path != field.Path && !p.Path.StartsWith(field.Path + ".", StringComparison.Ordinal))];

    /// <summary>What each of the objects has in each of the fields. The arrays of a column hold it only until the next field's.</summary>
    internal IEnumerable<TraitColumn> Columns(ComparedField field, IReadOnlyList<ValueReader.FieldPath> paths, (ulong Address, ClrType Type)[] objects)
    {
        Dictionary<string, bool[]> nulls = new(StringComparer.Ordinal);
        var values = new Codes(objects.Length);
        var types = new Codes(objects.Length);
        var empty = new Codes(objects.Length);
        var negative = new Codes(objects.Length);
        var isNull = new Codes(objects.Length);
        for (int f = 0; f < paths.Count; f++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            values.Clear();
            types.Clear();
            empty.Clear();
            negative.Clear();
            isNull.Clear();
            var compiled = new ValueReader.CompiledPath(new ValuePath(paths[f].Path, null), field.Name);

            // What is in a struct that is not there is null with it, which says nothing more.
            bool[]? without = paths[f].Nullable is { } nullable ? nulls.GetValueOrDefault(nullable.Path) : null;
            bool[]? own = paths[f].Access is { Form: ValueForm.Struct } ? new bool[objects.Length] : null;
            for (int i = 0; i < objects.Length; i++)
            {
                if (without?[i] == true)
                {
                    continue;
                }

                HeapValue value = _reader.Read(objects[i].Address, objects[i].Type, compiled);
                if (value.Form == ValueForm.Null)
                {
                    isNull.Set(i, default);
                    if (own is not null)
                    {
                        own[i] = true;
                    }

                    continue;
                }

                if (TypeKey(value) is { } type)
                {
                    types.Set(i, type);
                }

                if (IsEmpty(value))
                {
                    empty.Set(i, default);
                }
                else if (KeyOf(value) is { } key)
                {
                    values.Set(i, key);
                }

                if (IsNegative(value))
                {
                    negative.Set(i, default);
                }
            }

            if (own is not null)
            {
                nulls.Add(paths[f].Path, own);
            }

            // That every object holds one of the same type says only that it holds one.
            (TraitKind Kind, Codes Codes, int Fewest)[] columns =
                [(TraitKind.Value, values, 1), (TraitKind.Null, isNull, 1), (TraitKind.Type, types, 2), (TraitKind.Empty, empty, 1), (TraitKind.Negative, negative, 1)];
            foreach ((TraitKind kind, Codes codes, int fewest) in columns)
            {
                if (codes.Count >= fewest)
                {
                    yield return new TraitColumn(f, kind, codes.Values, codes.Count);
                }
            }
        }
    }

    /// <summary>How many elements the array or the list at an address has, and how many of them are without a value; null when they are not references or whole numbers, or cannot be read.</summary>
    public (ClrType Type, long Count, long Missing)? Elements(ulong collection, MissingValue missing)
    {
        if (_heap.GetObjectType(collection) is not { } type)
        {
            return null;
        }

        ulong array = collection;
        ClrType? arrayType = type;
        int count;
        if (type.IsArray)
        {
            count = _heap.GetObject(collection, type).AsArray().Length;
        }
        else if (type.DisplayName?.StartsWith("System.Collections.Generic.List<", StringComparison.Ordinal) == true && type.GetFieldByName("_items") is { } items && type.GetFieldByName("_size") is { } size)
        {
            array = items.ReadObject(collection, interior: false).Address;
            count = size.Read<int>(collection, interior: false);
            arrayType = array == 0 ? null : _heap.GetObjectType(array);
        }
        else
        {
            return null;
        }

        if (arrayType is not { IsArray: true, ComponentType: var component, ComponentSize: > 0 and <= 8 and var width } || count < 0 || count > _heap.GetObject(array, arrayType).AsArray().Length
            || !(missing == MissingValue.Null ? component is null or { IsObjectReference: true } : component is { IsPrimitive: true } and not { ElementType: ClrElementType.Float or ClrElementType.Double }))
        {
            return null;
        }

        long without = 0;
        Span<byte> part = new byte[Math.Min(count, CancellationInterval) * width];
        ulong at = array + arrayType.ElementsOffset;
        for (int read = 0; read < count;)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            Span<byte> bytes = part[..(Math.Min(count - read, CancellationInterval) * width)];
            if (_memory.Read(at + ((ulong)read * (ulong)width), bytes) != bytes.Length)
            {
                return null;
            }

            for (; bytes.Length > 0; bytes = bytes[width..], read++)
            {
                without += bytes[..width].ContainsAnyExcept((byte)0) ? 0 : 1;
            }
        }

        return (type, count, without);
    }

    public void Dispose() => _keys.Dispose();

    private FieldState StateOf(ulong address, ClrType type, ComparedField field)
    {
        HeapValue value = _reader.Read(address, type, field.Compiled);
        return value.Form switch
        {
            ValueForm.Unreadable or ValueForm.Absent => FieldState.NotRead,
            // A field without a number, such as that of a box or of a nullable number, does not have 0 in it.
            ValueForm.Null => field.Missing == MissingValue.Null ? FieldState.Missing : FieldState.Present,
            _ => field.Missing == MissingValue.Zero && value.IsNumber && value.ToDouble() == 0 ? FieldState.Missing : FieldState.Present,
        };
    }

    // Every object, or as many of each side as are enough, picked by their number so that the same dump gives the same answer.
    private (ulong Address, ClrType Type)[] Sample(ComparedField field, int most, out bool[] missing)
    {
        long others = field.Count - field.CountMissing - field.CountNotRead;
        long mostMissing = Math.Max(most / 2, most - others);
        long mostOthers = most - Math.Min(mostMissing, field.CountMissing);
        List<(ulong, ClrType)> objects = [];
        List<bool> without = [];
        for (int i = 0; i < field.Count; i++)
        {
            FieldState state = field.StateAt(i);
            bool isMissing = state == FieldState.Missing;
            if (state != FieldState.NotRead && Scatter((ulong)i) % (ulong)(isMissing ? field.CountMissing : others) < (ulong)(isMissing ? mostMissing : mostOthers)
                && _heap.GetObjectType(field.AddressAt(i)) is { } type)
            {
                objects.Add((field.AddressAt(i), type));
                without.Add(isMissing);
            }
        }

        missing = [.. without];
        return [.. objects];
    }

    // The finalizer of SplitMix64: numbers in a row come out unrelated.
    private static ulong Scatter(ulong value)
    {
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EB;
        return value ^ (value >> 31);
    }

    // The trait counted over every object; null when that shows it is none, or the dump does not show the field of each.
    private SharedTrait? Measure(ComparedField field, string path, TraitKind kind, (ulong Address, ClrType Type) example)
    {
        var compiled = new ValueReader.CompiledPath(new ValuePath(path, null), field.Name);
        HeapValue shown = _reader.Read(example.Address, example.Type, compiled);
        ValueKey? key = kind switch
        {
            TraitKind.Value => KeyOf(shown),
            TraitKind.Type => TypeKey(shown),
            _ => null,
        };
        long shared = 0;
        long sharedByOthers = 0;
        int used = 0;
        for (int i = 0; i < field.Count; i++)
        {
            if (i % CancellationInterval == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            ulong address = field.AddressAt(i);
            FieldState state = field.StateAt(i);
            if (state == FieldState.NotRead)
            {
                continue;
            }

            HeapValue value = _heap.GetObjectType(address) is { } type ? _reader.Read(address, type, compiled) : HeapValue.Unreadable;
            if (value.Form == ValueForm.Unreadable)
            {
                return null;
            }

            bool has = kind switch
            {
                TraitKind.Value => value.Form == shown.Form && !IsEmpty(value) && KeyOf(value) == key,
                TraitKind.Null => value.Form == ValueForm.Null,
                TraitKind.Type => TypeKey(value) == key,
                TraitKind.Empty => IsEmpty(value),
                _ => IsNegative(value),
            };
            if (has)
            {
                shared += state == FieldState.Missing ? 1 : 0;
                sharedByOthers += state == FieldState.Missing ? 0 : 1;
                used += field.Used.Contains(address) ? 1 : 0;
            }
        }

        return !TraitFinder.IsTelling(shared, field.CountMissing, sharedByOthers, field.Count - field.CountNotRead - field.CountMissing) ? null : new SharedTrait
        {
            Kind = kind,
            Field = path,
            Value = kind switch
            {
                TraitKind.Value => _writer.Write(shown),
                TraitKind.Type => _writer.Write(new HeapValue(ValueForm.TypeName, Type: TypeOf(shown))),
                _ => null,
            },
            Count = shared,
            CountOfOthers = sharedByOthers,
            Used = field.Used.Count == 0 ? null : used == field.Used.Count,
        };
    }

    // The type of the object that a field holds; null for a value that is in the object itself.
    private ClrType? TypeOf(HeapValue value) => value switch
    {
        { Boxed: { } box } => box,
        { Form: ValueForm.Object } => value.Type,
        { Form: ValueForm.Text } => _heap.StringType,
        _ => null,
    };

    private ValueKey? TypeKey(HeapValue value) => TypeOf(value) is { } type ? _keys.Of(new HeapValue(ValueForm.TypeName, Type: type)) : null;

    private ValueKey? KeyOf(HeapValue value) => value.Form is ValueForm.Absent or ValueForm.Unreadable or ValueForm.Null or ValueForm.Struct ? null : _keys.Of(value);

    private bool IsEmpty(HeapValue value) => value is { Form: ValueForm.Object, Type: { } type }
        && (type.IsArray ? _memory.Read(value.Address + (ulong)_memory.PointerSize, out int length) && length == 0
            : _reader.Collections.IsCollection(type) && _reader.Collections.Read(value.Address, type, ComputedValue.Count) is { Form: ValueForm.Integer, Bits: var count } && count == 0);

    private static bool IsNegative(HeapValue value) => value.IsNumber && value.ToDouble() < 0;

    /// <summary>Which of a field's values each object has, by numbers from 0 up in the order they are met; -1 for none.</summary>
    private sealed class Codes(int objects)
    {
        private readonly Dictionary<ValueKey, int> _codes = [];

        public int[] Values { get; } = new int[objects];

        public int Count => _codes.Count;

        public void Set(int index, ValueKey key)
        {
            if (!_codes.TryGetValue(key, out int code))
            {
                _codes.Add(key, code = _codes.Count);
            }

            Values[index] = code;
        }

        public void Clear()
        {
            Values.AsSpan().Fill(-1);
            _codes.Clear();
        }
    }
}

/// <summary>Whether an object has a value in the field that objects are compared by.</summary>
internal enum FieldState : byte
{
    Present,
    Missing,
    NotRead,
}

/// <summary>A field to compare the objects of a type by, and the objects found.</summary>
/// <param name="type">The type.</param>
/// <param name="derived">Whether the objects of the types that derive from it are compared too.</param>
/// <param name="declaredAs">The class derived from it that the code declares the object as, by the name the runtime has for it: only its objects are compared, with those of the classes derived from that one.</param>
/// <param name="path">The field, as queries name it.</param>
/// <param name="token">The field's token in the metadata.</param>
/// <param name="missing">What it is without.</param>
internal sealed class ComparedField(ClrType type, bool derived, string? declaredAs, string path, int token, MissingValue missing) : IDisposable
{
    private readonly LargeList<ulong> _objects = new();
    private readonly LargeList<FieldState> _states = new();
    private bool _isNarrowed;

    public ClrType Type { get; private set; } = type;

    public string Name => As ?? Type.DisplayName!;

    /// <summary>The class that the code declares the object as, while only its name is known.</summary>
    public string? As { get; private set; } = declaredAs;

    public bool Derived { get; private set; } = derived;

    public string Path => path;

    public int Token => token;

    public MissingValue Missing => missing;

    public ValueReader.CompiledPath Compiled { get; private set; } = new(new ValuePath(path, null), type.DisplayName);

    /// <summary>The objects whose field the code read, by address.</summary>
    public HashSet<ulong> Used { get; } = [];

    public int Count => _objects.Count;

    public long CountMissing { get; private set; }

    public long CountNotRead { get; private set; }

    /// <summary>The heap query that lists the live objects without a value.</summary>
    /// <param name="show">The fields to show of each.</param>
    public HeapQuery Query(IReadOnlyList<string> show) => new()
    {
        From = new HeapQuerySource { Type = Name, Derived = Derived },
        Where = [new HeapQueryCondition { Field = path, Op = QueryOperator.Eq, Value = missing == MissingValue.Zero ? QueryLiteral.Of(0) : QueryLiteral.Null }],
        Show = show.Count > 0 ? show : null,
    };

    /// <summary>Whether a query can name the objects: those of different instantiations of one generic type have no name together.</summary>
    public bool HasName => !Derived || _isNarrowed || As is not null || !ObjectReader.IsGeneric(Type);

    /// <summary>Whether the objects of a type are compared.</summary>
    public bool Has(ClrType other) => HasName ? other.DisplayName == Name || (Derived && HeapQueryRun.IsA(other, Name)) : IsInstantiation(other);

    private bool IsInstantiation(ClrType other)
    {
        ClrType? of = other;
        while (of is not null && (of.MetadataToken != Type.MetadataToken || of.Module?.Address != Type.Module?.Address))
        {
            of = of.BaseType;
        }

        return of is not null;
    }

    /// <summary>Names the type that all the objects found are of, or are derived from.</summary>
    public void Narrow(ClrType to, bool derived)
    {
        (Type, Derived, As, _isNarrowed) = (to, derived, null, true);
        Compiled = new ValueReader.CompiledPath(new ValuePath(path, null), Name);
    }

    public void Add(ulong address, FieldState state)
    {
        _objects.Add(address);
        _states.Add(state);
        CountMissing += state == FieldState.Missing ? 1 : 0;
        CountNotRead += state == FieldState.NotRead ? 1 : 0;
    }

    public ulong AddressAt(int index) => _objects[index];

    public FieldState StateAt(int index) => _states[index];

    public void Dispose()
    {
        _objects.Dispose();
        _states.Dispose();
    }
}
