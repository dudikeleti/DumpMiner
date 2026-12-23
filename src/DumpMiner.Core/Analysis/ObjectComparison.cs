// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Analysis;

/// <summary>
/// Two objects of one dump's heap compared, as <c>dumpminer compare-objects --json</c> writes it: the fields of two
/// objects matched by name, the elements of two arrays index by index, or the characters of two strings. Two values
/// are equal when their bytes are: a reference when it is to the same object, a number when it has the same bits.
/// </summary>
public sealed record ObjectComparison
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the comparison.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when both objects were read and every runtime in the dump was opened; partial when they were read but
    /// another runtime could not be opened; failed when a heap walk cannot see the dump's heap, with
    /// <see cref="ReasonCode"/> saying why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the objects were not compared; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The first object; null when the objects were not read.</summary>
    public required ComparedObject? Left { get; init; }

    /// <summary>The second object; null when the objects were not read.</summary>
    public required ComparedObject? Right { get; init; }

    /// <summary>Whether both objects have the same type, that is the same method table; null when they were not read.</summary>
    public required bool? SameType { get; init; }

    /// <summary>What was compared; null when the objects were not read.</summary>
    public required ComparedContent? Compared { get; init; }

    /// <summary>
    /// Whether what was compared is the same: true when nothing differs and everything was compared, false when something
    /// differs or the objects are of kinds that do not compare, and null when nothing differs but some of it could not
    /// be compared, or the objects were not read. Two objects of different types can have equal fields.
    /// </summary>
    public required bool? Equal { get; init; }

    /// <summary>
    /// Fields, elements or characters that differ; each index that only one of two arrays or strings has counts as
    /// one. Null when nothing was compared.
    /// </summary>
    public required long? Differences { get; init; }

    /// <summary>
    /// Fields, elements or characters that could not be compared, because the dump lacks their memory or a field is a
    /// struct whose fields are not listed; null when nothing was compared.
    /// </summary>
    public required long? NotCompared { get; init; }

    /// <summary>
    /// Every field of either object, the fields of structs held inline flattened as <c>field.inner</c>: first those of
    /// <see cref="Left"/> in its order, each with the field of the same name and declaring type in
    /// <see cref="Right"/>, then the fields only <see cref="Right"/> has. Null unless <see cref="Compared"/> is
    /// <see cref="ComparedContent.Fields"/>.
    /// </summary>
    public required IReadOnlyList<FieldComparison>? Fields { get; init; }

    /// <summary>The arrays' lengths and the elements that differ; null unless <see cref="Compared"/> is <see cref="ComparedContent.Elements"/>.</summary>
    public required ElementComparison? Elements { get; init; }

    /// <summary>The strings' lengths and where they first differ; null unless <see cref="Compared"/> is <see cref="ComparedContent.Text"/>.</summary>
    public required TextComparison? Text { get; init; }

    /// <summary>Compares the objects that start at <paramref name="left"/> and <paramref name="right"/> in an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="left">Where the first object starts.</param>
    /// <param name="right">Where the second object starts; it can be the first.</param>
    /// <param name="options">Which differing elements of two arrays to list.</param>
    /// <param name="cancellationToken">Cancels comparing the elements of large arrays or the text of long strings.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="UnknownObjectException">No object of the managed heap starts at one of the addresses.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ObjectComparison Compare(DumpSession session, ulong left, ulong right, ComparisonOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ComparisonOptions.Validate(options);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new ObjectComparison
            {
                SchemaVersion = AnalysisReport.CurrentSchemaVersion,
                Tool = ToolInfo.Current,
                Dump = dump,
                Status = AnalysisStatus.Failed,
                ReasonCode = shortfall,
                Left = null,
                Right = null,
                SameType = null,
                Compared = null,
                Equal = null,
                Differences = null,
                NotCompared = null,
                Fields = null,
                Elements = null,
                Text = null,
            };
        }

        ClrHeap heap = session.Runtime!.Heap;
        (ClrObject leftObject, ClrType leftType, ClrSegment leftSegment) = ObjectReader.At(heap, left) ?? throw new UnknownObjectException(left);
        (ClrObject rightObject, ClrType rightType, ClrSegment rightSegment) = ObjectReader.At(heap, right) ?? throw new UnknownObjectException(right);
        var comparer = new ObjectComparer(heap, new FieldSignatures(session), options, cancellationToken);
        ComparedContent compared = ObjectComparer.Comparable(leftType, rightType, heap.Runtime.DataTarget.DataReader.PointerSize);
        (long? differences, long? notCompared, IReadOnlyList<FieldComparison>? fields, ElementComparison? elements, TextComparison? text) = compared switch
        {
            ComparedContent.Fields => comparer.Fields(leftObject, leftType, rightObject, rightType),
            ComparedContent.Elements => comparer.Elements(leftObject, leftType, rightObject, rightType),
            ComparedContent.Text => comparer.Text(leftObject, rightObject),
            _ => (null, null, null, null, null),
        };
        return new ObjectComparison
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = RetainedAnalysis.StatusOf(dump, measured: true),
            ReasonCode = null,
            Left = Describe(leftObject, leftType, leftSegment),
            Right = Describe(rightObject, rightType, rightSegment),
            SameType = leftType.MethodTable == rightType.MethodTable,
            Compared = compared,
            Equal = differences is not { } count ? false : count > 0 ? false : notCompared > 0 ? null : true,
            Differences = differences,
            NotCompared = notCompared,
            Fields = fields,
            Elements = elements,
            Text = text,
        };
    }

    private static ComparedObject Describe(ClrObject obj, ClrType type, ClrSegment segment)
    {
        HeapObject described = ObjectReader.Describe(obj, type, segment);
        return new ComparedObject(described.Address, described.Type, Hex.Address(type.MethodTable), described.Size, described.Generation);
    }
}

/// <summary>One of two objects compared.</summary>
/// <param name="Address">Where it starts.</param>
/// <param name="Type">Full name of its type, as the dump names it.</param>
/// <param name="MethodTable">The address of its type's method table: two objects have the same type when they have the same one.</param>
/// <param name="Size">Its size in bytes, with its header, as the garbage collector counts it.</param>
/// <param name="Generation">The part of the heap it is in; null when the dump does not say.</param>
public sealed record ComparedObject(string Address, string Type, string MethodTable, long Size, ObjectGeneration? Generation);

/// <summary>What two objects compare by. New kinds may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ComparedContent>))]
public enum ComparedContent
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The fields of two objects that are neither arrays nor strings, matched by name; their types can differ.</summary>
    Fields,

    /// <summary>The elements of two arrays of one type, or of two arrays of references, index by index.</summary>
    Elements,

    /// <summary>The characters of two strings.</summary>
    Text,

    /// <summary>
    /// Nothing: an array compares only with an array of its type, or of references with another of references, a string
    /// only with a string, and any other object only with another that is neither.
    /// </summary>
    None,
}

/// <summary>A field of two objects compared.</summary>
public sealed record FieldComparison
{
    /// <summary>The field's name, as <see cref="ObjectField.Name"/>.</summary>
    public required string Name { get; init; }

    /// <summary>The type that declares it, when an object has another field of the same name; null otherwise.</summary>
    public required string? DeclaringType { get; init; }

    /// <summary>The field of the first object; null when only the second has it.</summary>
    public required ObjectField? Left { get; init; }

    /// <summary>The field of the second object; null when only the first has it.</summary>
    public required ObjectField? Right { get; init; }

    /// <summary>
    /// Whether both hold the same bytes; false when only one object has the field, or it holds a reference in one and a
    /// value in the other; null when they could not be compared.
    /// </summary>
    public required bool? Equal { get; init; }
}

/// <summary>Two arrays compared.</summary>
/// <param name="LeftLength">Number of elements of the first array.</param>
/// <param name="RightLength">Number of elements of the second array.</param>
/// <param name="Total">Number of elements that differ or could not be compared, those before the element offset included.</param>
/// <param name="Skip">Number of them before the element offset, left out of <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether more of them follow <see cref="Items"/>.</param>
/// <param name="NextElement">The index the next differing element is at, to pass as the element offset; null when none follows <see cref="Items"/>.</param>
/// <param name="Items">
/// The elements that differ or could not be compared, from the element offset asked for, in index order. An element
/// of an index only one array has is null in the other.
/// </param>
public sealed record ElementComparison(int LeftLength, int RightLength, int Total, int Skip, bool Truncated, int? NextElement, IReadOnlyList<ElementDifference> Items);

/// <summary>An index at which two arrays differ, or could not be compared.</summary>
/// <param name="Index">The index, in storage order.</param>
/// <param name="Left">The element of the first array; null when it has none at this index.</param>
/// <param name="Right">The element of the second array; null when it has none at this index.</param>
/// <param name="Equal">False when the elements differ or only one array has the index; null when the dump lacks their memory.</param>
public sealed record ElementDifference(int Index, ArrayElement? Left, ArrayElement? Right, bool? Equal);

/// <summary>Two strings compared, without their text.</summary>
/// <param name="LeftLength">Number of UTF-16 characters in the first string.</param>
/// <param name="RightLength">Number of UTF-16 characters in the second string.</param>
/// <param name="FirstDifference">
/// The index of the first character that differs among those compared, or the shorter length when one string starts
/// with the other; null when no character differs.
/// </param>
public sealed record TextComparison(int LeftLength, int RightLength, int? FirstDifference);

/// <summary>Which differing elements an <see cref="ObjectComparison"/> of two arrays lists. Every element is compared.</summary>
public sealed record ComparisonOptions
{
    /// <summary>Default <see cref="MaxElements"/>.</summary>
    public const int DefaultMaxElements = 100;

    /// <summary>The index from which differing elements are listed.</summary>
    public int ElementOffset { get; init; }

    /// <summary>Most differing elements listed; 0 for all.</summary>
    public int MaxElements { get; init; } = DefaultMaxElements;

    internal static void Validate(ComparisonOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.ElementOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxElements);
    }
}

/// <summary>Compares the contents of two heap objects byte by byte, for an <see cref="ObjectComparison"/>.</summary>
internal sealed class ObjectComparer(ClrHeap heap, FieldSignatures signatures, ComparisonOptions options, CancellationToken cancellationToken)
{
    /// <summary>How much of each array or string is read at once.</summary>
    private const int ChunkBytes = 1 << 16;

    private readonly IDataReader _memory = heap.Runtime.DataTarget.DataReader;
    private readonly ObjectReader _reader = new(heap, signatures, cancellationToken);

    /// <summary>What two objects of these types compare by.</summary>
    public static ComparedContent Comparable(ClrType left, ClrType right, int pointerSize) => (left, right) switch
    {
        ({ IsString: true }, { IsString: true }) => ComparedContent.Text,
        ({ IsArray: true }, { IsArray: true }) when left.MethodTable == right.MethodTable || (HoldsReferences(left, pointerSize) && HoldsReferences(right, pointerSize)) => ComparedContent.Elements,
        ({ IsString: false, IsArray: false }, { IsString: false, IsArray: false }) => ComparedContent.Fields,
        _ => ComparedContent.None,
    };

    // An array of references; one whose element type the dump does not describe is when each element is a single pointer the collector follows.
    private static bool HoldsReferences(ClrType arrayType, int pointerSize) =>
        arrayType.ComponentType is { } element ? element.IsObjectReference : arrayType.ContainsPointers && arrayType.ComponentSize == pointerSize;

    public (long?, long?, IReadOnlyList<FieldComparison>?, ElementComparison?, TextComparison?) Fields(ClrObject left, ClrType leftType, ClrObject right, ClrType rightType)
    {
        List<int> leftSizes = [];
        List<int> rightSizes = [];
        List<ObjectField> leftFields = _reader.Fields(leftType, left.Address, interior: false, leftSizes);
        List<ObjectField> rightFields = _reader.Fields(rightType, right.Address, interior: false, rightSizes);

        Dictionary<(string, string?), int> rightIndex = [];
        for (int i = 0; i < rightFields.Count; i++)
        {
            rightIndex.TryAdd((rightFields[i].Name, rightFields[i].DeclaringType), i);
        }

        List<FieldComparison> fields = new(leftFields.Count);
        bool[] matched = new bool[rightFields.Count];
        for (int i = 0; i < leftFields.Count; i++)
        {
            ObjectField field = leftFields[i];
            if (rightIndex.TryGetValue((field.Name, field.DeclaringType), out int j))
            {
                matched[j] = true;
                bool? equal = Same(left.Address, field, leftSizes[i], right.Address, rightFields[j], rightSizes[j]);
                fields.Add(new FieldComparison { Name = field.Name, DeclaringType = field.DeclaringType, Left = field, Right = rightFields[j], Equal = equal });
            }
            else
            {
                fields.Add(new FieldComparison { Name = field.Name, DeclaringType = field.DeclaringType, Left = field, Right = null, Equal = false });
            }
        }

        for (int j = 0; j < rightFields.Count; j++)
        {
            if (!matched[j])
            {
                fields.Add(new FieldComparison { Name = rightFields[j].Name, DeclaringType = rightFields[j].DeclaringType, Left = null, Right = rightFields[j], Equal = false });
            }
        }

        return (fields.Count(f => f.Equal == false), fields.Count(f => f.Equal is null), fields, null, null);
    }

    private bool? Same(ulong leftObject, ObjectField left, int leftSize, ulong rightObject, ObjectField right, int rightSize)
    {
        if (left.Kind != right.Kind)
        {
            return false;
        }

        if (leftSize == ObjectReader.EmptyStruct && rightSize == ObjectReader.EmptyStruct)
        {
            return true;
        }

        if (leftSize == 0 || rightSize == 0)
        {
            return null;
        }

        if (leftSize != rightSize || leftSize < 0)
        {
            return false;
        }

        Span<byte> leftBytes = stackalloc byte[leftSize];
        Span<byte> rightBytes = stackalloc byte[rightSize];
        return _memory.Read(leftObject + (ulong)left.Offset, leftBytes) == leftSize && _memory.Read(rightObject + (ulong)right.Offset, rightBytes) == rightSize
            ? leftBytes.SequenceEqual(rightBytes)
            : null;
    }

    public (long?, long?, IReadOnlyList<FieldComparison>?, ElementComparison?, TextComparison?) Elements(ClrObject left, ClrType leftType, ClrObject right, ClrType rightType)
    {
        int leftLength = left.AsArray().Length;
        int rightLength = right.AsArray().Length;
        int common = Math.Min(leftLength, rightLength);
        int componentSize = leftType.ComponentSize;
        ulong leftStart = ObjectReader.FirstElement(left, leftType, leftLength);
        ulong rightStart = ObjectReader.FirstElement(right, rightType, rightLength);

        long differences = 0;
        long notCompared = 0;
        int listed = 0;
        int skip = 0;
        List<ElementDifference> items = [];
        int? next = null;
        void Note(int index, bool? equal)
        {
            if (equal == true)
            {
                return;
            }

            listed++;
            if (equal is null)
            {
                notCompared++;
            }
            else
            {
                differences++;
            }

            if (index < options.ElementOffset)
            {
                skip++;
                return;
            }

            if (next is not null)
            {
                return;
            }

            if (options.MaxElements != 0 && items.Count == options.MaxElements)
            {
                next = index;
                return;
            }

            items.Add(new ElementDifference(index, index < leftLength ? _reader.Element(left, index) : null, index < rightLength ? _reader.Element(right, index) : null, equal));
        }

        if (common > 0 && componentSize > 0)
        {
            int perChunk = Math.Max(1, ChunkBytes / componentSize);
            byte[] leftBuffer = new byte[perChunk * componentSize];
            byte[] rightBuffer = new byte[perChunk * componentSize];
            for (int first = 0; first < common; first += perChunk)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(perChunk, common - first);
                int bytes = count * componentSize;
                ulong offset = (ulong)first * (ulong)componentSize;
                int leftRead = leftStart == 0 ? 0 : _memory.Read(leftStart + offset, leftBuffer.AsSpan(0, bytes));
                int rightRead = rightStart == 0 ? 0 : _memory.Read(rightStart + offset, rightBuffer.AsSpan(0, bytes));
                for (int k = 0; k < count; k++)
                {
                    int from = k * componentSize;
                    int to = from + componentSize;
                    bool? equal = to <= leftRead && to <= rightRead
                        ? leftBuffer.AsSpan(from, componentSize).SequenceEqual(rightBuffer.AsSpan(from, componentSize))
                        : ElementEqual(leftStart, rightStart, (ulong)(first + k) * (ulong)componentSize, componentSize);
                    Note(first + k, equal);
                }
            }
        }
        else if (common > 0)
        {
            notCompared += common;
        }

        // Each index only one array has differs; list them up to the page's end without walking the rest.
        int longer = Math.Max(leftLength, rightLength);
        differences += longer - common;
        skip += Math.Max(0, Math.Min(options.ElementOffset, longer) - common);
        for (int index = Math.Max(common, options.ElementOffset); index < longer && next is null; index++)
        {
            if (options.MaxElements != 0 && items.Count == options.MaxElements)
            {
                next = index;
                break;
            }

            items.Add(new ElementDifference(index, index < leftLength ? _reader.Element(left, index) : null, index < rightLength ? _reader.Element(right, index) : null, Equal: false));
        }

        // Not differences + notCompared: the elements of a type with no component size count as not compared but are not listed.
        int total = listed + longer - common;
        return (differences, notCompared, null, new ElementComparison(leftLength, rightLength, total, skip, next is not null, next, items), null);
    }

    // One element read on its own, when a chunk could not be read whole; null when either side's memory is missing.
    private bool? ElementEqual(ulong leftStart, ulong rightStart, ulong offset, int size)
    {
        if (leftStart == 0 || rightStart == 0)
        {
            return null;
        }

        byte[] leftBytes = new byte[size];
        byte[] rightBytes = new byte[size];
        return _memory.Read(leftStart + offset, leftBytes) == size && _memory.Read(rightStart + offset, rightBytes) == size
            ? leftBytes.AsSpan().SequenceEqual(rightBytes)
            : null;
    }

    public (long?, long?, IReadOnlyList<FieldComparison>?, ElementComparison?, TextComparison?) Text(ClrObject left, ClrObject right)
    {
        // A string is its method table, its length as an int, then its characters.
        int pointerSize = _memory.PointerSize;
        if (!_memory.Read(left.Address + (ulong)pointerSize, out int leftLength) || leftLength < 0 ||
            !_memory.Read(right.Address + (ulong)pointerSize, out int rightLength) || rightLength < 0)
        {
            throw new InvalidDataException("The dump lacks a string's length.");
        }

        ulong leftStart = left.Address + (ulong)pointerSize + sizeof(int);
        ulong rightStart = right.Address + (ulong)pointerSize + sizeof(int);
        int common = Math.Min(leftLength, rightLength);
        long differences = Math.Max(leftLength, rightLength) - common;
        long notCompared = 0;
        int? firstDifference = null;
        const int perChunk = ChunkBytes / sizeof(char);
        char[] leftBuffer = new char[perChunk];
        char[] rightBuffer = new char[perChunk];
        for (int first = 0; first < common; first += perChunk)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(perChunk, common - first);
            ulong offset = (ulong)first * sizeof(char);
            int leftRead = _memory.Read(leftStart + offset, MemoryMarshal.AsBytes(leftBuffer.AsSpan(0, count))) / sizeof(char);
            int rightRead = _memory.Read(rightStart + offset, MemoryMarshal.AsBytes(rightBuffer.AsSpan(0, count))) / sizeof(char);
            int read = Math.Min(leftRead, rightRead);
            notCompared += count - read;
            for (int k = 0; k < read; k++)
            {
                if (leftBuffer[k] != rightBuffer[k])
                {
                    differences++;
                    firstDifference ??= first + k;
                }
            }
        }

        if (firstDifference is null && leftLength != rightLength)
        {
            firstDifference = common;
        }

        return (differences, notCompared, null, null, new TextComparison(leftLength, rightLength, firstDifference));
    }
}
