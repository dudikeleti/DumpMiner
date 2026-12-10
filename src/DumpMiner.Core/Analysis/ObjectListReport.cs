// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The live objects of one type, largest first, as <c>dumpminer objects --json</c> writes it: where to start looking
/// inside the objects of a type that a type report lists.
/// </summary>
public sealed record ObjectListReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the heap was measured and every runtime in the dump was opened; partial when the heap was measured
    /// but another runtime could not be opened; failed when the heap was not measured, with <see cref="ReasonCode"/>
    /// saying why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The full name of the type listed, as the dump and the type report name it.</summary>
    public required string Type { get; init; }

    /// <summary>The live heap; null when it was not measured.</summary>
    public required LiveHeapTotals? Heap { get; init; }

    /// <summary>The live objects of the type; null when the heap was not measured.</summary>
    public required LiveObjectList? Objects { get; init; }

    /// <summary>How long it took. Not deterministic: ignore it when comparing reports.</summary>
    public required ObjectListTiming Timing { get; init; }

    /// <summary>Lists the live objects of one type of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">The type, and which of its objects to list.</param>
    /// <param name="cancellationToken">Cancels the walk of the heap.</param>
    /// <exception cref="ArgumentException">The type name is empty, or a limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ObjectListReport Read(DumpSession session, ObjectListOptions options, CancellationToken cancellationToken = default)
    {
        ObjectListOptions.Validate(options);
        return ObjectList.Take(session, options.Type, cancellationToken).Report(options);
    }
}

/// <summary>Live objects of one type, largest first, then by address.</summary>
/// <param name="Total">Number of live objects of the type: its count in the type report.</param>
/// <param name="Bytes">Bytes of the live objects of the type, each counted by its own size only: its bytes in the type report.</param>
/// <param name="Skip">Number of objects before <see cref="Items"/>, in this order; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether objects follow <see cref="Items"/>.</param>
/// <param name="Items">The objects.</param>
public sealed record LiveObjectList(long Total, long Bytes, int Skip, bool Truncated, IReadOnlyList<HeapObject> Items);

/// <summary>How long an object list took, in milliseconds.</summary>
/// <param name="TotalMs">From opening the heap to the list of the type's live objects.</param>
public sealed record ObjectListTiming(double TotalMs);

/// <summary>Which objects an <see cref="ObjectListReport"/> lists.</summary>
public sealed record ObjectListOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>
    /// The full name of the type, as the type report names it: types of that name in every application domain or load
    /// context, and <c>(unknown type)</c> for objects whose type has no name.
    /// </summary>
    public required string Type { get; init; }

    /// <summary>Number of objects to leave out first, largest first.</summary>
    public int Skip { get; init; }

    /// <summary>Most objects listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(ObjectListOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrEmpty(options.Type);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
    }
}

/// <summary>
/// The live objects of one type of a dump, found once, from which reports of different pages are listed: an engine keeps
/// it while its dump is open, so that a host pages through it without walking the heap again.
/// </summary>
public sealed class ObjectList
{
    // Null when the heap was not measured.
    private readonly ClrHeap? _heap;
    private readonly List<(ulong Address, ulong Size)> _objects;
    private readonly long _bytes;

    private ObjectList(DumpSummary dump, OutcomeReason? reason, string type, ClrHeap? heap, List<(ulong Address, ulong Size)> objects, LiveHeapTotals? heapTotals, double totalMs)
    {
        Dump = dump;
        Reason = reason;
        Type = type;
        _heap = heap;
        _objects = objects;
        _bytes = objects.Sum(static o => (long)o.Size);
        HeapTotals = heapTotals;
        TotalMs = totalMs;
    }

    /// <summary>The full name of the type listed.</summary>
    public string Type { get; }

    private DumpSummary Dump { get; }

    private OutcomeReason? Reason { get; }

    private LiveHeapTotals? HeapTotals { get; }

    private double TotalMs { get; }

    /// <summary>Walks the live objects of an open dump and keeps those of one type, largest first.</summary>
    /// <param name="session">The open dump; it stays open while the list is used.</param>
    /// <param name="type">The full name of the type, as the type report names it.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="ArgumentException"><paramref name="type"/> is empty.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ObjectList Take(DumpSession session, string type, CancellationToken cancellationToken = default) =>
        Take(session, type, counted: null, cancellationToken);

    /// <summary>As <see cref="Take(DumpSession, string, CancellationToken)"/>, and hands what the walk counted to <paramref name="counted"/>.</summary>
    internal static ObjectList Take(DumpSession session, string type, Action<LiveCount>? counted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrEmpty(type);
        long start = Stopwatch.GetTimestamp();
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new(dump, shortfall, type, null, [], null, RetainedAnalysis.Elapsed(start));
        }

        // The same walk as the type report's census, so that the type's objects add up to its count and bytes there.
        var graph = new HeapGraph(session.Runtime!, cancellationToken, takeCensus: true, collect: t => string.Equals(t.Name ?? HeapGraph.UnknownType, type, StringComparison.Ordinal));
        LiveCount live = LiveCount.Of(dump, graph, start);
        counted?.Invoke(live);
        List<(ulong Address, ulong Size)> objects = graph.Collected!;
        CollectionsMarshal.AsSpan(objects).Sort(static (a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : a.Address.CompareTo(b.Address));
        objects.TrimExcess();
        return new(dump, null, type, session.Runtime!.Heap, objects, live.Totals, RetainedAnalysis.Elapsed(start));
    }

    /// <summary>The report of this list with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentException">
    /// <paramref name="options"/> names another type, or a limit in it is negative.
    /// </exception>
    public ObjectListReport Report(ObjectListOptions options)
    {
        ObjectListOptions.Validate(options);
        if (!string.Equals(options.Type, Type, StringComparison.Ordinal))
        {
            throw new ArgumentException($"This list holds the objects of {Type}, not of {options.Type}.", nameof(options));
        }

        int skip = Math.Min(options.Skip, _objects.Count);
        int count = options.Top == 0 ? _objects.Count - skip : Math.Min(options.Top, _objects.Count - skip);
        return new ObjectListReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = Dump,
            Status = RetainedAnalysis.StatusOf(Dump, measured: _heap is not null),
            ReasonCode = Reason,
            Type = Type,
            Heap = HeapTotals,
            Objects = _heap is null ? null : new LiveObjectList(_objects.Count, _bytes, skip, skip + count < _objects.Count, Describe(_heap, skip, count)),
            Timing = new ObjectListTiming(TotalMs),
        };
    }

    private HeapObject[] Describe(ClrHeap heap, int skip, int count)
    {
        ReadOnlySpan<(ulong Address, ulong Size)> objects = CollectionsMarshal.AsSpan(_objects).Slice(skip, count);
        var described = new HeapObject[objects.Length];
        for (int i = 0; i < objects.Length; i++)
        {
            (ulong address, ulong size) = objects[i];
            ObjectGeneration? generation = heap.GetSegmentByAddress(address) is { } segment ? ObjectReader.Generation(segment, address) : null;
            described[i] = new HeapObject(Hex.Address(address), Type, checked((long)size), generation);
        }

        return described;
    }
}
