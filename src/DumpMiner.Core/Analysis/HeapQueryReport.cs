// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// The answer to a <see cref="HeapQuery"/>, as <c>dumpminer query --json</c> writes it: the objects that match, with the
/// values asked for, or how many share each value. It states what is on the heap and judges nothing.
/// </summary>
public sealed record HeapQueryReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the heap was measured and every runtime in the dump was opened; partial when the heap was measured
    /// but another runtime could not be opened, or a damaged dump lost part of the heap, so the numbers are too low; failed
    /// when the heap was not measured. <see cref="ReasonCode"/> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The query that was asked.</summary>
    public required HeapQuery Query { get; init; }

    /// <summary>The live heap; null when it was not measured.</summary>
    public required LiveHeapTotals? Heap { get; init; }

    /// <summary>What the query found; null when the heap was not measured.</summary>
    public required HeapQueryResult? Result { get; init; }

    /// <summary>How long it took. Not deterministic: ignore it when comparing reports.</summary>
    public required HeapQueryTiming Timing { get; init; }

    /// <summary>Answers a query about an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="query">The query.</param>
    /// <param name="options">Which page of the answer to give, and how much of long texts.</param>
    /// <param name="cancellationToken">Cancels the walk of the heap.</param>
    /// <exception cref="ArgumentException">
    /// The query is not valid, or asks for a value that no object it looks at has, or compares a value with what it
    /// cannot be; the message says which and lists the choices.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static HeapQueryReport Read(DumpSession session, HeapQuery query, HeapQueryOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var measurements = new HeapMeasurements(session);

        // One page: the walk keeps only the objects up to its end, however many there are.
        return measurements.Query(query, options, onePage: true, cancellationToken);
    }
}

/// <summary>Which page of a query's answer to give.</summary>
public sealed record HeapQueryOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>Default <see cref="MaxTextLength"/>.</summary>
    public const int DefaultMaxTextLength = 200;

    /// <summary>What to do about a query that is refused because of <see cref="WithholdText"/>.</summary>
    public const string WithheldHint = "The user can allow what is in strings with --include-object-contents when starting the server.";

    /// <summary>Number of objects or groups to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most objects or groups listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    /// <summary>Most characters of a text given; 0 for all.</summary>
    public int MaxTextLength { get; init; } = DefaultMaxTextLength;

    /// <summary>
    /// Whether to leave out what is in strings: values give only their length, and a query that compares what is in a
    /// string is refused, as its answer would tell. For a server whose user did not allow the contents of objects.
    /// </summary>
    public bool WithholdText { get; init; }

    internal static void Validate(HeapQueryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxTextLength);
    }
}

/// <summary>A query compares what is in strings, and <see cref="HeapQueryOptions.WithholdText"/> leaves that out.</summary>
/// <param name="message">Which value it compares, and what can be asked instead.</param>
public sealed class WithheldTextException(string message) : ArgumentException(message);

/// <summary>What a <see cref="HeapQuery"/> found.</summary>
public sealed record HeapQueryResult
{
    /// <summary>Number of objects looked at: those of the query's type, liveness and part of the heap.</summary>
    public required long Examined { get; init; }

    /// <summary>
    /// Number of live objects of types that derive from the query's type, which were not looked at because the query
    /// asks for the type alone; null when it names no type, or looks at them too.
    /// </summary>
    public required long? DerivedNotExamined { get; init; }

    /// <summary>
    /// When no object looked at is of the query's type: types of the heap whose names resemble it, closest first, for a
    /// name that was cut short or misspelled. Null when there are none.
    /// </summary>
    public required IReadOnlyList<string>? SimilarTypes { get; init; }

    /// <summary>
    /// Number of the objects looked at that may match or not: the dump lacks the memory of a value a condition compares.
    /// They are not among <see cref="Matched"/>.
    /// </summary>
    public required long NotRead { get; init; }

    /// <summary>The objects that match, whatever the page and the smallest group listed.</summary>
    public required HeapQueryTotal Matched { get; init; }

    /// <summary>The types of the objects that match.</summary>
    public required HeapQueryTypes Types { get; init; }

    /// <summary>The objects that match; null when the query groups them.</summary>
    public required HeapQueryObjects? Objects { get; init; }

    /// <summary>The objects that match by value; null when the query does not group them.</summary>
    public required HeapQueryGroups? Groups { get; init; }

    /// <summary>What holds the objects that match; null when the query does not ask.</summary>
    public required HeapQueryHolders? Holders { get; init; }
}

/// <summary>Some of the objects a query matched, added up.</summary>
/// <param name="Count">Number of objects.</param>
/// <param name="Bytes">Bytes of the objects, each counted by its own size only.</param>
/// <param name="Sum">The total of the query's <see cref="HeapQuery.Sum"/>; null when it has none.</param>
/// <param name="Summed">Number of the objects whose value is in <paramref name="Sum"/>: a null has none to add. Null without a sum.</param>
public sealed record HeapQueryTotal(long Count, long Bytes, HeapQueryValue? Sum, long? Summed);

/// <summary>Types of the objects a query matched, most objects first, then by name.</summary>
/// <param name="Total">Number of types.</param>
/// <param name="Skip">Always 0: the first types are listed.</param>
/// <param name="Truncated">Whether types follow <see cref="Items"/>.</param>
/// <param name="Items">The types.</param>
public sealed record HeapQueryTypes(int Total, int Skip, bool Truncated, IReadOnlyList<HeapQueryType> Items);

/// <summary>The objects of one type that a query matched.</summary>
/// <param name="Name">The full name of the type.</param>
/// <param name="Count">Number of objects.</param>
/// <param name="Bytes">Bytes of the objects.</param>
public sealed record HeapQueryType(string Name, long Count, long Bytes);

/// <summary>Objects a query matched, in the query's order, then by address. Objects without a value to order by come last.</summary>
/// <param name="Total">Number of objects that match.</param>
/// <param name="Skip">Number of objects before <see cref="Items"/>, in this order.</param>
/// <param name="Truncated">Whether objects follow <see cref="Items"/>.</param>
/// <param name="Items">The objects.</param>
public sealed record HeapQueryObjects(long Total, int Skip, bool Truncated, IReadOnlyList<HeapQueryObject> Items);

/// <summary>An object a query matched.</summary>
public sealed record HeapQueryObject
{
    /// <summary>Where the object starts.</summary>
    public required string Address { get; init; }

    /// <summary>The full name of its type.</summary>
    public required string Type { get; init; }

    /// <summary>Its size in bytes, with its header, as the garbage collector counts it.</summary>
    public required long Size { get; init; }

    /// <summary>The part of the heap it is in; null when the dump does not say.</summary>
    public required ObjectGeneration? Generation { get; init; }

    /// <summary>Whether a root reaches it.</summary>
    public required bool Live { get; init; }

    /// <summary>The values the query's <see cref="HeapQuery.Show"/> asks for, in its order.</summary>
    public required IReadOnlyList<HeapQueryValue> Values { get; init; }

    /// <summary>
    /// The first fields and roots that hold the object, directly or through collections, as
    /// <see cref="HeapQueryHolder.Name"/> gives them; null when the query does not ask.
    /// </summary>
    public IReadOnlyList<string>? HeldBy { get; init; }
}

/// <summary>Groups of the objects a query matched, in the query's order.</summary>
/// <param name="Distinct">Number of different values, or combinations of them, however many objects have each.</param>
/// <param name="Total">Number of groups of at least the query's <see cref="HeapQuery.MinCount"/> objects.</param>
/// <param name="Skip">Number of groups before <see cref="Items"/>, in this order.</param>
/// <param name="Truncated">Whether groups follow <see cref="Items"/>.</param>
/// <param name="Items">The groups.</param>
public sealed record HeapQueryGroups(int Distinct, int Total, int Skip, bool Truncated, IReadOnlyList<HeapQueryGroup> Items);

/// <summary>The objects that share a value, or a combination of values.</summary>
/// <param name="Keys">The values, in the order of the query's <see cref="HeapQuery.GroupBy"/>.</param>
/// <param name="Objects">The objects of the group.</param>
/// <param name="Example">The address of one of them, the lowest: with <c>same-as</c> it asks for the others.</param>
public sealed record HeapQueryGroup(IReadOnlyList<HeapQueryValue> Keys, HeapQueryTotal Objects, string Example);

/// <summary>
/// The fields and roots that hold the objects a query matched, most objects first, then by name. An object is counted
/// once for each that holds it, so the counts can add up to more than the objects.
/// </summary>
/// <param name="Total">Number of fields and roots.</param>
/// <param name="Skip">Always 0: the first are listed.</param>
/// <param name="Truncated">Whether more follow <see cref="Items"/>.</param>
/// <param name="Items">The fields and roots.</param>
public sealed record HeapQueryHolders(int Total, int Skip, bool Truncated, IReadOnlyList<HeapQueryHolder> Items);

/// <summary>A field or root that holds objects: it references them, or a collection, array or delegate that does.</summary>
/// <param name="Name">The field, as <c>Namespace.Type.Field</c>, or the root.</param>
/// <param name="Root">What kind of root it is; null for a field of an object.</param>
/// <param name="Count">Number of the objects it holds.</param>
/// <param name="Bytes">Bytes of those objects.</param>
public sealed record HeapQueryHolder(string Name, RootKind? Root, long Count, long Bytes);

/// <summary>What a value is, and so what its text means.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<QueryValueKind>))]
[SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "The kinds are named after the values they are.")]
public enum QueryValueKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>No value: a null reference, an empty nullable, or a path that met a null on its way.</summary>
    Null,

    /// <summary>The object's type has no such value.</summary>
    Absent,

    /// <summary>The dump lacks the memory of the value, or does not describe its type.</summary>
    Unreadable,

    /// <summary><c>true</c> or <c>false</c>.</summary>
    Boolean,

    /// <summary>A whole number, or an enum's value.</summary>
    Integer,

    /// <summary>A floating-point or decimal number.</summary>
    Number,

    /// <summary>One character; a control character as <c>U+000A</c>.</summary>
    Character,

    /// <summary>Text, perhaps not all of it.</summary>
    Text,

    /// <summary>A GUID.</summary>
    Guid,

    /// <summary>A date, a time of day or both, in ISO 8601, with an offset or <c>Z</c> when the value has one.</summary>
    Time,

    /// <summary>A duration, as <c>1.02:03:04.5</c>: days, hours, minutes and seconds.</summary>
    Duration,

    /// <summary>The full name of a type.</summary>
    Type,

    /// <summary>An object, by its address.</summary>
    Object,

    /// <summary>A struct whose fields have names of their own.</summary>
    Struct,
}

/// <summary>A value of an object, as a report gives it.</summary>
public sealed record HeapQueryValue
{
    /// <summary>What the value is.</summary>
    public required QueryValueKind Kind { get; init; }

    /// <summary>The value; null for one that is null, absent, unreadable, a struct, or a text that is withheld. Numbers and times are written the same for every culture.</summary>
    public string? Text { get; init; }

    /// <summary>The name of an enum's value; null when it has none.</summary>
    public string? Member { get; init; }

    /// <summary>The type of an object or struct, or of the box a value was in.</summary>
    public string? Type { get; init; }

    /// <summary>Number of characters of a text that <see cref="Text"/> gives only the start of, or none; null when it gives all of it.</summary>
    public int? Length { get; init; }
}

/// <summary>How long a query took, in milliseconds.</summary>
/// <param name="TotalMs">From opening the heap to the answer; what an earlier query of the same open dump measured is not counted again.</param>
public sealed record HeapQueryTiming(double TotalMs);
