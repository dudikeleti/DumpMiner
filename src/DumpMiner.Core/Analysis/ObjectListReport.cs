// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The live objects of one type, or of every type from a size on, largest first, as <c>dumpminer objects --json</c>
/// writes it: where to start looking inside the objects of a type that a type report lists, or for the largest objects.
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

    /// <summary>The full name of the type listed, as the dump and the type report name it; null when every type is.</summary>
    public required string? Type { get; init; }

    /// <summary>The size from which objects are listed, in bytes; 0 lists every size.</summary>
    public required long MinBytes { get; init; }

    /// <summary>The live heap; null when it was not measured.</summary>
    public required LiveHeapTotals? Heap { get; init; }

    /// <summary>The live objects of the type at least <see cref="MinBytes"/> large; null when the heap was not measured.</summary>
    public required LiveObjectList? Objects { get; init; }

    /// <summary>How long it took. Not deterministic: ignore it when comparing reports.</summary>
    public required ObjectListTiming Timing { get; init; }

    /// <summary>Lists the live objects of one type of an open dump, or of every type from a size on.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">The type or the size, and which of the objects to list.</param>
    /// <param name="cancellationToken">Cancels the walk of the heap.</param>
    /// <exception cref="ArgumentException">
    /// The type name is empty, neither a type nor a size is given, or a limit in <paramref name="options"/> is negative.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ObjectListReport Read(DumpSession session, ObjectListOptions options, CancellationToken cancellationToken = default)
    {
        ObjectListOptions.Validate(options);

        // One page: the walk keeps only the objects up to its end, however many the type has.
        int? keep = options.Top > 0 ? (int)Math.Min(Array.MaxLength, (long)options.Skip + options.Top) : null;
        using ObjectList list = ObjectList.Take(session, options.Type, options.MinBytes, keep, counted: null, cancellationToken);
        return list.Report(options);
    }
}

/// <summary>Live objects, largest first, then by address.</summary>
/// <param name="Total">
/// Number of live objects listed: for a type with no minimum size, its count in the type report.
/// </param>
/// <param name="Bytes">
/// Bytes of those objects, each counted by its own size only: for a type with no minimum size, its bytes in the type report.
/// </param>
/// <param name="Skip">Number of objects before <see cref="Items"/>, in this order; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether objects follow <see cref="Items"/>.</param>
/// <param name="Items">The objects.</param>
/// <param name="MethodTables">
/// The method tables of the listed type, as SOS's <c>dumpheap -mt</c> takes them, lowest first: one for each module or
/// load context that defines a type of that name and has live objects of it. Empty when every type is listed.
/// </param>
public sealed record LiveObjectList(long Total, long Bytes, int Skip, bool Truncated, IReadOnlyList<HeapObject> Items, IReadOnlyList<string> MethodTables);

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
    /// context, and <c>(unknown type)</c> for objects whose type has no name. Null lists every type, which needs
    /// <see cref="MinBytes"/>.
    /// </summary>
    public string? Type { get; init; }

    /// <summary>The size from which objects are listed, in bytes, with their headers; 0 lists every size.</summary>
    public long MinBytes { get; init; }

    /// <summary>Number of objects to leave out first, largest first.</summary>
    public int Skip { get; init; }

    /// <summary>Most objects listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(ObjectListOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Type is { Length: 0 })
        {
            throw new ArgumentException("The type name is empty.", nameof(options));
        }

        if (options.Type is null && options.MinBytes <= 0)
        {
            throw new ArgumentException("Name a type, a minimum size above 0, or both: every object of every type is the whole heap.", nameof(options));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(options.MinBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
    }
}

/// <summary>
/// The live objects of one type of a dump, or of every type from a size on, found once, from which reports of different
/// pages are listed: an engine keeps it while its dump is open, so that a host pages through it without walking the heap
/// again. The objects are memory-mapped when many (<see cref="LargeArray{T}"/>), so listing a type with tens of millions
/// of objects does not take the process's memory; dispose the list to release them.
/// </summary>
public sealed class ObjectList : IDisposable
{
    // Null when the heap was not measured.
    private readonly ClrHeap? _heap;
    private readonly LargeArray<(ulong Address, ulong Size)> _objects;
    private readonly string[] _methodTables;
    private readonly int _kept;
    private readonly long _total;
    private readonly long _bytes;

    private ObjectList(DumpSummary dump, OutcomeReason? reason, string? type, long minBytes, ClrHeap? heap, ObjectCollector? objects, string[] methodTables, LiveHeapTotals? heapTotals, double totalMs)
    {
        _methodTables = methodTables;
        Dump = dump;
        Reason = reason;
        Type = type;
        MinBytes = minBytes;
        _heap = heap;
        (_objects, _kept) = objects?.TakeSorted() ?? (LargeArray<(ulong, ulong)>.Create(0), 0);
        _total = objects?.Count ?? 0;
        _bytes = objects?.Bytes ?? 0;
        HeapTotals = heapTotals;
        TotalMs = totalMs;
    }

    /// <summary>The full name of the type listed; null for every type.</summary>
    public string? Type { get; }

    /// <summary>The size from which objects are listed, in bytes.</summary>
    public long MinBytes { get; }

    private DumpSummary Dump { get; }

    private OutcomeReason? Reason { get; }

    private LiveHeapTotals? HeapTotals { get; }

    private double TotalMs { get; }

    /// <summary>
    /// Walks the live objects of an open dump and keeps those of one type, or of every type, from a size on, largest
    /// first.
    /// </summary>
    /// <param name="session">The open dump; it stays open while the list is used.</param>
    /// <param name="type">The full name of the type, as the type report names it; null for every type.</param>
    /// <param name="minBytes">The size from which objects are kept, in bytes; 0 for every size.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="type"/> is empty, or null with <paramref name="minBytes"/> 0; or <paramref name="minBytes"/> is negative.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ObjectList Take(DumpSession session, string? type, long minBytes = 0, CancellationToken cancellationToken = default) =>
        Take(session, type, minBytes, keep: null, counted: null, cancellationToken);

    /// <summary>
    /// As <see cref="Take(DumpSession, string, long, CancellationToken)"/>, keeping only the <paramref name="keep"/>
    /// largest objects when it is set, and handing what the walk counted to <paramref name="counted"/>.
    /// </summary>
    internal static ObjectList Take(DumpSession session, string? type, long minBytes, int? keep, Action<LiveCount>? counted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ObjectListOptions.Validate(new ObjectListOptions { Type = type, MinBytes = minBytes });
        long start = Stopwatch.GetTimestamp();
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new(dump, shortfall, type, minBytes, null, null, [], null, RetainedAnalysis.Elapsed(start));
        }

        // The same walk as the type report's census, so that the type's objects add up to its count and bytes there.
        Func<ClrType, bool> collect = type is null ? static _ => true : t => string.Equals(t.Name ?? HeapGraph.UnknownType, type, StringComparison.Ordinal);
        using var objects = new ObjectCollector(keep);
        var graph = new HeapGraph(session.Runtime!, cancellationToken, takeCensus: true, collect, (ulong)minBytes, objects);
        LiveCount live = LiveCount.Of(dump, graph, start);
        counted?.Invoke(live);
        string[] methodTables = type is null ? [] : [.. graph.CollectedMethodTables.Order().Select(Hex.Address)];
        return new(dump, null, type, minBytes, session.Runtime!.Heap, objects, methodTables, live.Totals, RetainedAnalysis.Elapsed(start));
    }

    /// <summary>Whether this list holds the objects <paramref name="options"/> asks for.</summary>
    public bool Holds(ObjectListOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return string.Equals(options.Type, Type, StringComparison.Ordinal) && options.MinBytes == MinBytes
            && (_kept == _total || (options.Top > 0 && (long)options.Skip + options.Top <= _kept));
    }

    /// <summary>The report of this list with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentException">
    /// <paramref name="options"/> names another type, asks for objects past those the list kept, or a limit in it is
    /// negative.
    /// </exception>
    public ObjectListReport Report(ObjectListOptions options)
    {
        ObjectListOptions.Validate(options);
        if (!Holds(options))
        {
            throw new ArgumentException(
                $"This list holds the {_kept} largest objects of {Type ?? "every type"} from {MinBytes} bytes, not those {options.Type ?? "every type"} from {options.MinBytes} bytes that the options ask for.", nameof(options));
        }

        int skip = (int)Math.Min(options.Skip, _total);
        int count = (int)(options.Top == 0 ? _total - skip : Math.Min(options.Top, _total - skip));
        return new ObjectListReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = Dump,
            Status = RetainedAnalysis.StatusOf(Dump, measured: _heap is not null),
            ReasonCode = Reason,
            Type = Type,
            MinBytes = MinBytes,
            Heap = HeapTotals,
            Objects = _heap is null ? null : new LiveObjectList(_total, _bytes, skip, skip + count < _total, Describe(_heap, skip, count), _methodTables),
            Timing = new ObjectListTiming(TotalMs),
        };
    }

    /// <summary>Releases the memory-mapped objects.</summary>
    public void Dispose() => ((IDisposable)_objects).Dispose();

    private HeapObject[] Describe(ClrHeap heap, int skip, int count)
    {
        ReadOnlySpan<(ulong Address, ulong Size)> objects = _objects.Span.Slice(skip, count);
        var described = new HeapObject[objects.Length];
        for (int i = 0; i < objects.Length; i++)
        {
            (ulong address, ulong size) = objects[i];
            ObjectGeneration? generation = heap.GetSegmentByAddress(address) is { } segment ? ObjectReader.Generation(segment, address) : null;
            described[i] = new HeapObject(Hex.Address(address), Type ?? heap.GetObjectType(address)?.Name ?? HeapGraph.UnknownType, checked((long)size), generation);
        }

        return described;
    }
}

/// <summary>
/// The objects a walk of the heap picks for an <see cref="ObjectList"/>: every one, or only the largest when a page of
/// them is all that is needed, and how many there were and their bytes either way. Many objects are memory-mapped.
/// </summary>
internal sealed class ObjectCollector(int? keep) : IDisposable
{
    // Every object, or a heap of the largest with the one that would be dropped next at its root.
    private readonly LargeList<(ulong Address, ulong Size)> _objects = new();

    /// <summary>Number of objects picked.</summary>
    public long Count { get; private set; }

    /// <summary>Bytes of the objects picked.</summary>
    public long Bytes { get; private set; }

    public void Add(ulong address, ulong size)
    {
        Count++;
        Bytes += (long)size;
        if (keep is not { } limit || _objects.Count < limit)
        {
            _objects.Add((address, size));
            if (keep is not null)
            {
                SiftUp(_objects.Span, _objects.Count - 1);
            }
        }
        else if (limit > 0 && Before((address, size), _objects[0]))
        {
            _objects[0] = (address, size);
            SiftDown(_objects.Span, 0);
        }
    }

    /// <summary>Hands over the objects kept, largest first, then by address, and how many there are; the collector is left empty.</summary>
    public (LargeArray<(ulong Address, ulong Size)> Objects, int Count) TakeSorted()
    {
        int count = _objects.Count;
        LargeArray<(ulong Address, ulong Size)> objects = _objects.Detach();
        objects.Span[..count].Sort(static (a, b) => Before(a, b) ? -1 : Before(b, a) ? 1 : 0);
        return (objects, count);
    }

    public void Dispose() => _objects.Dispose();

    // The order of a list: larger first, then lower addresses.
    private static bool Before((ulong Address, ulong Size) a, (ulong Address, ulong Size) b) =>
        a.Size != b.Size ? a.Size > b.Size : a.Address < b.Address;

    // A binary heap whose root is the object that comes last in the list's order.
    private static void SiftUp(Span<(ulong Address, ulong Size)> heap, int index)
    {
        while (index > 0)
        {
            int parent = (index - 1) / 2;
            if (!Before(heap[parent], heap[index]))
            {
                return;
            }

            (heap[parent], heap[index]) = (heap[index], heap[parent]);
            index = parent;
        }
    }

    private static void SiftDown(Span<(ulong Address, ulong Size)> heap, int index)
    {
        while (true)
        {
            int last = index;
            foreach (int child in (ReadOnlySpan<int>)[(2 * index) + 1, (2 * index) + 2])
            {
                if (child < heap.Length && Before(heap[last], heap[child]))
                {
                    last = child;
                }
            }

            if (last == index)
            {
                return;
            }

            (heap[last], heap[index]) = (heap[index], heap[last]);
            index = last;
        }
    }
}
