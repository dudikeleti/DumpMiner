// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// How many items the collections of .NET's libraries hold and have room for, and how many elements of an array are in
/// use. A leak rule needs a collection's history and reads fewer of them (<see cref="ClrCollections"/>).
/// </summary>
internal sealed class CollectionReader(ClrHeap heap)
{
    private const int ScanBytes = 1 << 16;
    private const string Generic = "System.Collections.Generic.";
    private const string Concurrent = "System.Collections.Concurrent.";
    private const string Immutable = "System.Collections.Immutable.";

    // Items in a chain of objects are counted one by one; a damaged chain could go round for ever.
    private const int MaxLinks = 1 << 28;

    // Count: the field with the number of items, or with the object whose InnerCount has it. Free: the field with the
    // number of places in the count that a removed item left. Items: the array with a place for each item. Names of
    // .NET, then of .NET Framework.
    private static readonly Dictionary<string, Names> s_layouts = new(StringComparer.Ordinal)
    {
        [Generic + "List"] = new("_size", null, "_items"),
        [Generic + "Queue"] = new("_size", null, "_array"),
        [Generic + "Stack"] = new("_size", null, "_array"),
        [Generic + "Deque"] = new("_size", null, "_array"),
        [Generic + "PriorityQueue"] = new("_size", null, "_nodes"),
        [Generic + "Dictionary"] = new("_count|count", "_freeCount|freeCount", "_entries|entries"),
        [Generic + "HashSet"] = new("_count|m_count", "_freeCount", "_entries|_slots|m_slots"),
        [Generic + "SortedList"] = new("_size", null, "keys|_keys"),
        [Generic + "SortedSet"] = new("count|_count", null, null),
        [Generic + "SortedDictionary"] = new("_set", null, null, "count|_count"),
        [Generic + "LinkedList"] = new("count|_count", null, null),
        [Immutable + "ImmutableList"] = new("_root", null, null, "_count"),
        [Immutable + "ImmutableDictionary"] = new("_count", null, null),
        [Immutable + "ImmutableHashSet"] = new("_count", null, null),
        [Immutable + "ImmutableSortedDictionary"] = new("_count", null, null),
        [Immutable + "ImmutableSortedSet"] = new("_root", null, null, "_count"),
        ["System.Collections.ArrayList"] = new("_size", null, "_items"),
        ["System.Collections.Hashtable"] = new("_count|count", null, "_buckets|buckets"),
        ["System.Collections.Queue"] = new("_size", null, "_array"),
        ["System.Collections.Stack"] = new("_size", null, "_array"),
        ["System.Collections.SortedList"] = new("_size", null, "keys|_keys"),
    };

    private readonly IDataReader _memory = heap.Runtime.DataTarget.DataReader;
    private readonly ulong _pointerSize = (ulong)heap.Runtime.DataTarget.DataReader.PointerSize;
    private readonly Dictionary<ulong, Shape?> _shapes = [];
    private readonly Dictionary<ulong, ClrInstanceField?> _next = [];
    private readonly byte[] _buffer = new byte[ScanBytes];
    private ulong _lastType;
    private Shape? _lastShape;

    private enum Kind
    {
        /// <summary>A collection with its number of items in a field.</summary>
        Counted,
        ConcurrentDictionary,

        /// <summary>A collection of objects that each have some of the items, chained by references.</summary>
        Chained,

        /// <summary>An array of objects or structs.</summary>
        ArrayOfItems,

        /// <summary>An array of numbers, characters or bytes: data, not items.</summary>
        ArrayOfData,
    }

    // A collection whose items are in objects chained by references: the field with the first of them, the one that leads
    // to the next, and, unless each holds one item, how each counts its own.
    private static readonly Dictionary<string, Chain> s_chains = new(StringComparer.Ordinal)
    {
        [Concurrent + "ConcurrentStack"] = new("_head|m_head", "_next|m_next", null),
        [Concurrent + "ConcurrentQueue"] = new("_head|m_head", "_nextSegment|m_next", CountOfSegment),
        [Concurrent + "SingleProducerSingleConsumerQueue"] = new("_head|m_head", "_next|m_next", CountOfSharedSegment),
        [Concurrent + "ConcurrentBag"] = new("_workStealingQueues|m_headList", "_nextQueue|m_nextList", static (reader, address, type) =>
            reader.Number(address, type, "_addTakeCount|m_count") is { } added && reader.Number(address, type, "_stealCount|m_stealCount") is { } stolen ? added - stolen : null),
    };

    private delegate long? CountLink(CollectionReader reader, ulong address, ClrType type);

    private sealed record Chain(string First, string Next, CountLink? Count);

    private sealed record Names(string Count, string? Free, string? Items, string? InnerCount = null);

    private sealed record Shape(Kind Kind)
    {
        /// <summary>The field with the number of items, or with the object that has it.</summary>
        public ClrInstanceField? Count { get; init; }

        /// <summary>The names the field with the number of items can have in the object <see cref="Count"/> references; null when that is the number.</summary>
        public string? InnerCount { get; init; }

        public Chain? Chain { get; init; }

        public ClrInstanceField? Free { get; init; }

        public ClrInstanceField? Items { get; init; }

        /// <summary>The reference fields of the collection, any of which may hold an array it uses inside.</summary>
        public ClrInstanceField[] References { get; init; } = [];
    }

    /// <summary>Whether the computed value is one of the items or places of a collection or an array.</summary>
    public static bool IsOfItems(ComputedValue function) =>
        function is ComputedValue.Count or ComputedValue.Capacity or ComputedValue.Filled or ComputedValue.FillPercent or ComputedValue.UnusedBytes;

    /// <summary>Whether the type is a collection this version reads, not an array.</summary>
    public bool IsCollection(ClrType type) => ShapeOf(type) is { Kind: Kind.Counted or Kind.ConcurrentDictionary or Kind.Chained };

    /// <summary>One of the computed values of a collection or an array; absent for any other object.</summary>
    public HeapValue Read(ulong address, ClrType type, ComputedValue function)
    {
        if (ShapeOf(type) is not { } shape)
        {
            return HeapValue.Absent;
        }

        if (function == ComputedValue.Count)
        {
            return shape.Kind switch
            {
                Kind.ArrayOfData => HeapValue.Absent,
                Kind.ArrayOfItems => Length(address) is { } length ? HeapValue.Of(length) : HeapValue.Unreadable,
                _ => Count(address, shape) is { } count ? HeapValue.Of(count) : HeapValue.Unreadable,
            };
        }

        if (!TryItems(address, type, shape, out ulong items, out ClrType? itemsType))
        {
            return HeapValue.Absent;
        }

        // A collection that never held an item may have no array yet.
        if (items == 0)
        {
            return function == ComputedValue.FillPercent ? HeapValue.Absent : HeapValue.Of(0);
        }

        if (itemsType is not { IsArray: true, ComponentSize: > 0 and var itemBytes } || Length(items) is not { } capacity)
        {
            return HeapValue.Unreadable;
        }

        if (function == ComputedValue.Capacity)
        {
            return HeapValue.Of(capacity);
        }

        if (capacity == 0)
        {
            return function == ComputedValue.FillPercent ? HeapValue.Absent : HeapValue.Of(0);
        }

        // An array says nothing of its places but what is in them.
        long? filled = shape.Kind == Kind.Counted ? Count(address, shape) : NonZero(items, itemsType, (int)capacity);
        return filled is not { } used ? HeapValue.Unreadable : function switch
        {
            ComputedValue.Filled => HeapValue.Of(used),
            ComputedValue.UnusedBytes => HeapValue.Of((capacity - used) * itemBytes),
            _ => new HeapValue(ValueForm.Double, BitConverter.DoubleToUInt64Bits(100.0 * used / capacity)),
        };
    }

    /// <summary>
    /// Marks the arrays that the collection at <paramref name="address"/> keeps its items in, which are part of it and no
    /// collections of their own.
    /// </summary>
    public void MarkParts(ulong address, ClrType type, ObjectMarks parts)
    {
        if (ShapeOf(type) is not { Kind: Kind.Counted or Kind.ConcurrentDictionary or Kind.Chained } shape)
        {
            return;
        }

        foreach (ulong reference in ReferencesOf(address, shape.References))
        {
            if (heap.GetObjectType(reference) is not { } target)
            {
                continue;
            }

            if (target.IsArray)
            {
                parts.AddReference(reference);
            }
            else if (shape.Kind == Kind.ConcurrentDictionary)
            {
                MarkArraysOf(reference, target, parts);
            }
        }

        // The links of a stack hold one item each, and no array.
        if (shape.Chain is { Count: not null } chain)
        {
            foreach ((ulong link, ClrType linkType) in Links(address, type, chain))
            {
                MarkArraysOf(link, linkType, parts);
            }
        }
    }

    private void MarkArraysOf(ulong address, ClrType type, ObjectMarks parts)
    {
        foreach (ulong inner in ReferencesOf(address, type.Fields.Where(static f => f.IsObjectReference)))
        {
            if (heap.GetObjectType(inner) is { IsArray: true })
            {
                parts.AddReference(inner);
            }
        }
    }

    private IEnumerable<ulong> ReferencesOf(ulong address, IEnumerable<ClrInstanceField> fields) =>
        fields.Select(f => _memory.ReadPointer(f.GetAddress(address), out ulong target) ? target : 0).Where(static t => t != 0);

    // The array whose places the collection fills; false when it has none, as a tree or a chain of nodes.
    private bool TryItems(ulong address, ClrType type, Shape shape, out ulong items, out ClrType? itemsType)
    {
        (items, itemsType) = (0, null);
        switch (shape.Kind)
        {
            case Kind.ArrayOfData or Kind.ArrayOfItems:
                (items, itemsType) = (address, type);
                return true;
            case Kind.Counted when shape.Items is { } field:
                return Follow(address, field, out items, out itemsType);
            case Kind.ConcurrentDictionary:
                return Tables(address, type) is var (tables, tablesType) && Named(tablesType, "_buckets|m_buckets") is { } buckets && Follow(tables, buckets, out items, out itemsType);
            default:
                return false;
        }
    }

    private bool Follow(ulong address, ClrInstanceField field, out ulong target, out ClrType? type)
    {
        type = null;
        if (!_memory.ReadPointer(field.GetAddress(address), out target))
        {
            return false;
        }

        type = target == 0 ? null : heap.GetObjectType(target);
        return true;
    }

    private long? Count(ulong address, Shape shape) => shape.Kind switch
    {
        Kind.ConcurrentDictionary => CountOfTables(address, heap.GetObjectType(address)!),
        Kind.Chained => CountOfLinks(address, heap.GetObjectType(address)!, shape.Chain!),
        _ => CountInField(address, shape),
    };

    private long? CountInField(ulong address, Shape shape)
    {
        (ulong at, ClrInstanceField? field) = (address, shape.Count);
        if (shape.InnerCount is { } inner)
        {
            if (!Follow(address, field!, out at, out ClrType? type))
            {
                return null;
            }

            // An empty stack has no first node.
            if (at == 0)
            {
                return 0;
            }

            // The type of the field may be one the runtime never loaded; that of the object is known.
            field = type is null ? null : Named(type, inner);
        }

        int free = 0;
        return field is not null && _memory.Read(field.GetAddress(at), out int count) &&
            (shape.Free is null || _memory.Read(shape.Free.GetAddress(address), out free)) && count >= free && free >= 0
            ? count - free
            : null;
    }

    // Each lock of a concurrent dictionary counts the items it guards.
    private long? CountOfTables(ulong address, ClrType type)
    {
        if (Tables(address, type) is not var (tables, tablesType) ||
            Named(tablesType, "_countPerLock|m_countPerLock") is not { } field ||
            !Follow(tables, field, out ulong counts, out ClrType? countsType) || countsType is not { IsArray: true } || Length(counts) is not { } length)
        {
            return null;
        }

        int[] perLock = new int[length];
        ulong first = ObjectReader.FirstElement(heap.GetObject(counts, countsType), countsType, length);
        if (length > 0 && (first == 0 || _memory.Read(first, MemoryMarshal.AsBytes(perLock.AsSpan())) != length * sizeof(int)))
        {
            return null;
        }

        return perLock.Sum(static c => (long)c);
    }

    private (ulong Address, ClrType Type)? Tables(ulong address, ClrType type) =>
        Named(type, "_tables|m_tables") is { } field && Follow(address, field, out ulong tables, out ClrType? tablesType) && tablesType is not null ? (tables, tablesType) : null;

    private long? CountOfLinks(ulong address, ClrType type, Chain chain)
    {
        long items = 0;
        foreach ((ulong link, ClrType linkType) in Links(address, type, chain))
        {
            if (chain.Count is not { } count)
            {
                items++;
            }
            else if (count(this, link, linkType) is { } inLink)
            {
                items += inLink;
            }
            else
            {
                return null;
            }
        }

        return items;
    }

    private IEnumerable<(ulong Address, ClrType Type)> Links(ulong address, ClrType type, Chain chain)
    {
        ulong next = address;
        ClrType? nextType = type;
        ClrInstanceField? field = Named(type, chain.First);
        for (int i = 0; i < MaxLinks && field is not null && Follow(next, field, out next, out nextType) && nextType is not null; i++)
        {
            yield return (next, nextType);
            field = _next.TryGetValue(nextType.MethodTable, out ClrInstanceField? known) ? known : _next[nextType.MethodTable] = Named(nextType, chain.Next);
        }
    }

    // Items lie between a segment's head and tail, which only grow: a slot is found from them by a mask. A segment closed
    // to new items has twice its length added to its tail. A segment of .NET Framework is an array and two indexes.
    private static long? CountOfSegment(CollectionReader reader, ulong segment, ClrType type)
    {
        if (reader.Number(segment, type, "m_low") is { } low && reader.Number(segment, type, "m_high") is { } high)
        {
            // Threads that found the segment full have moved its last index past its end.
            return type.GetFieldByName("m_array") is { } items && reader.Follow(segment, items, out ulong places, out _) && reader.Length(places) is { } size
                ? Math.Max(0, Math.Min(high, size - 1) - low + 1)
                : null;
        }

        if (type.GetFieldByName("_headAndTail") is not { Type: { } positions } headAndTail ||
            positions.GetFieldByName("Head") is not { } head || positions.GetFieldByName("Tail") is not { } tail ||
            type.GetFieldByName("_slots") is not { } slots || !reader.Follow(segment, slots, out ulong array, out _) || reader.Length(array) is not { } length ||
            type.GetFieldByName("_frozenForEnqueues") is not { } frozen)
        {
            return null;
        }

        ulong at = headAndTail.GetAddress(segment);
        return reader._memory.Read(at + (ulong)head.Offset, out int first) && reader._memory.Read(at + (ulong)tail.Offset, out int end) && reader._memory.Read(frozen.GetAddress(segment), out byte closed)
            ? Math.Clamp(end - (closed != 0 ? 2L * length : 0) - first, 0, length)
            : null;
    }

    // The queue of a channel or a dataflow block with one producer and one consumer. The indexes of a segment are in a
    // struct whose layout ClrMD does not know, but a place that an item was taken from is cleared.
    private static long? CountOfSharedSegment(CollectionReader reader, ulong segment, ClrType type) =>
        Named(type, "_array|m_array") is { } items && reader.Follow(segment, items, out ulong array, out ClrType? arrayType) && arrayType is not null && reader.Length(array) is { } length
            ? reader.NonZero(array, arrayType, length)
            : null;

    private int? Number(ulong address, ClrType type, string field) =>
        Named(type, field) is { } found && _memory.Read(found.GetAddress(address), out int number) ? number : null;

    /// <summary>The number of elements of an array, over all its dimensions.</summary>
    private int? Length(ulong array) => _memory.Read(array + _pointerSize, out int length) && length >= 0 ? length : null;

    /// <summary>How many of an array's elements have a byte other than zero.</summary>
    private long? NonZero(ulong array, ClrType type, int length)
    {
        ulong at = ObjectReader.FirstElement(heap.GetObject(array, type), type, length);
        if (at == 0)
        {
            return null;
        }

        int size = type.ComponentSize;
        byte[] buffer = size > _buffer.Length ? new byte[size] : _buffer;
        int perRead = buffer.Length / size;
        long filled = 0;
        for (int left = length; left > 0;)
        {
            int elements = Math.Min(left, perRead);
            Span<byte> bytes = buffer.AsSpan(0, elements * size);
            if (_memory.Read(at, bytes) != bytes.Length)
            {
                return null;
            }

            filled += elements - Zeros(bytes, size, elements);
            at += (ulong)bytes.Length;
            left -= elements;
        }

        return filled;
    }

    private static int Zeros(ReadOnlySpan<byte> bytes, int size, int elements)
    {
        switch (size)
        {
            case 1:
                return bytes.Count((byte)0);
            case 2:
                return MemoryMarshal.Cast<byte, ushort>(bytes).Count((ushort)0);
            case 4:
                return MemoryMarshal.Cast<byte, uint>(bytes).Count(0u);
            case 8:
                return MemoryMarshal.Cast<byte, ulong>(bytes).Count(0ul);
        }

        int zeros = 0;
        for (int i = 0; i < elements; i++)
        {
            if (!bytes.Slice(i * size, size).ContainsAnyExcept((byte)0))
            {
                zeros++;
            }
        }

        return zeros;
    }

    private Shape? ShapeOf(ClrType type)
    {
        if (type.MethodTable != _lastType)
        {
            if (!_shapes.TryGetValue(type.MethodTable, out Shape? shape))
            {
                _shapes.Add(type.MethodTable, shape = Create(type));
            }

            (_lastType, _lastShape) = (type.MethodTable, shape);
        }

        return _lastShape;
    }

    private static Shape? Create(ClrType type)
    {
        if (type.IsArray)
        {
            // An element type the dump does not describe: a struct or a number tells itself from a reference only.
            bool data = type.ComponentType is { } element ? element.IsPrimitive || element.IsEnum || element.IsPointer : !type.ContainsPointers;
            return new Shape(data ? Kind.ArrayOfData : Kind.ArrayOfItems);
        }

        for (ClrType? current = type; current is not null; current = current.BaseType)
        {
            string? name = SimpleName(current);
            Shape? shape = name switch
            {
                // The tree inside a SortedDictionary, which counts its items itself.
                null or Generic + "TreeSet" => null,
                Concurrent + "ConcurrentDictionary" => new Shape(Kind.ConcurrentDictionary),
                _ when s_chains.TryGetValue(name, out Chain? chain) => new Shape(Kind.Chained) { Chain = chain },
                _ when s_layouts.TryGetValue(name, out Names? names) => Counted(current, names),
                _ => null,
            };
            if (shape is not null)
            {
                return shape with { References = [.. type.Fields.Where(static f => f.IsObjectReference)] };
            }

            if (name == Generic + "TreeSet")
            {
                return null;
            }
        }

        return null;
    }

    private static Shape? Counted(ClrType type, Names names) =>
        Named(type, names.Count) is not { } count ? null : new Shape(Kind.Counted)
        {
            Count = count,
            InnerCount = names.InnerCount,
            Free = names.Free is null ? null : Named(type, names.Free),
            Items = names.Items is null ? null : Named(type, names.Items),
        };

    private static ClrInstanceField? Named(ClrType type, string alternatives)
    {
        foreach (string name in alternatives.Split('|'))
        {
            if (type.GetFieldByName(name) is { } field)
            {
                return field;
            }
        }

        return null;
    }

    // The name without type arguments; null for a type nested in another, such as a collection's enumerator.
    private static string? SimpleName(ClrType type) =>
        type.DisplayName is not { } name ? null
        : name.IndexOf('<', StringComparison.Ordinal) is var arguments and >= 0 ? (name.EndsWith('>') && !name.AsSpan(0, arguments).Contains('+') ? name[..arguments] : null)
        : name.Contains('+', StringComparison.Ordinal) ? null
        : name;
}
