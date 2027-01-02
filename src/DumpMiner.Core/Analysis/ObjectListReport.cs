// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The objects of one type or method table, or of every type from a size on, largest first, as
/// <c>dumpminer objects --json</c> writes it: where to start looking inside the objects of a type that a type report
/// lists, or for the largest objects. The live ones by default, or the dead ones or all of them, in every part of the
/// heap or one.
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
    /// but another runtime could not be opened, or a damaged dump lost part of the heap, so the numbers are too low; failed
    /// when the heap was not measured. <see cref="ReasonCode"/> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The full name of the type listed, as the dump and the type report name it; null when every type is.</summary>
    public required string? Type { get; init; }

    /// <summary>The size from which objects are listed, in bytes; 0 lists every size.</summary>
    public required long MinBytes { get; init; }

    /// <summary>The size up to which objects are listed, in bytes; null for no limit.</summary>
    public long? MaxBytes { get; init; }

    /// <summary>The method table whose objects are listed, as <c>0x…</c>; null when they are listed by <see cref="Type"/> or size.</summary>
    public string? MethodTable { get; init; }

    /// <summary>Which objects are listed: live by default, as in documents that do not say.</summary>
    public Liveness Liveness { get; init; }

    /// <summary>The part of the heap whose objects are listed; null for the whole heap.</summary>
    public ObjectGeneration? Generation { get; init; }

    /// <summary>The live heap; null when it was not measured.</summary>
    public required LiveHeapTotals? Heap { get; init; }

    /// <summary>The objects listed; null when the heap was not measured.</summary>
    public required LiveObjectList? Objects { get; init; }

    /// <summary>How long it took. Not deterministic: ignore it when comparing reports.</summary>
    public required ObjectListTiming Timing { get; init; }

    /// <summary>Lists the objects of one type or method table of an open dump, or of every type from a size on.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">The type, method table or size, and which of the objects to list.</param>
    /// <param name="cancellationToken">Cancels the walk of the heap.</param>
    /// <exception cref="ArgumentException">
    /// The type name is empty, neither a type, a method table nor a size is given, or a limit in
    /// <paramref name="options"/> is negative.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ObjectListReport Read(DumpSession session, ObjectListOptions options, CancellationToken cancellationToken = default)
    {
        ObjectListOptions.Validate(options);

        // One page: the walk keeps only the objects up to its end, however many there are.
        int? keep = options.Top > 0 ? (int)Math.Min(Array.MaxLength, (long)options.Skip + options.Top) : null;
        using ObjectList list = ObjectList.Take(session, options, keep, counted: null, cancellationToken);
        return list.Report(options);
    }
}

/// <summary>Objects, largest first, then by address.</summary>
/// <param name="Total">
/// Number of objects listed: for a type with no size limits, its count in the type report of the same objects.
/// </param>
/// <param name="Bytes">
/// Bytes of those objects, each counted by its own size only: for a type with no size limits, its bytes in the type
/// report of the same objects.
/// </param>
/// <param name="Skip">Number of objects before <see cref="Items"/>, in this order; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether objects follow <see cref="Items"/>.</param>
/// <param name="Items">The objects.</param>
/// <param name="MethodTables">
/// The method tables of the listed objects, as SOS's <c>dumpheap -mt</c> takes them, lowest first: for a type, one for
/// each module or load context that defines a type of that name and has objects in the list. Empty when every type is
/// listed.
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
    /// <see cref="MethodTable"/> or <see cref="MinBytes"/>.
    /// </summary>
    public string? Type { get; init; }

    /// <summary>The method table whose objects to list, as <c>0x…</c>, instead of a <see cref="Type"/> name.</summary>
    public string? MethodTable { get; init; }

    /// <summary>The size from which objects are listed, in bytes, with their headers; 0 lists every size.</summary>
    public long MinBytes { get; init; }

    /// <summary>The size up to which objects are listed, in bytes, with their headers; null for no limit.</summary>
    public long? MaxBytes { get; init; }

    /// <summary>Which objects to list: the live ones by default.</summary>
    public Liveness Liveness { get; init; }

    /// <summary>The part of the heap whose objects to list; null for the whole heap.</summary>
    public ObjectGeneration? Generation { get; init; }

    /// <summary>Number of objects to leave out first, largest first.</summary>
    public int Skip { get; init; }

    /// <summary>Most objects listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    /// <summary>The method table of <see cref="MethodTable"/>; null when none is given.</summary>
    internal ulong? MethodTableAddress => MethodTable is { } text && ObjectReport.TryParseAddress(text, out ulong address) ? address : null;

    internal static void Validate(ObjectListOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Type is { Length: 0 })
        {
            throw new ArgumentException("The type name is empty.", nameof(options));
        }

        if (options.MethodTable is not null && (options.MethodTableAddress is not { } methodTable || methodTable == 0))
        {
            throw new ArgumentException($"The method table {options.MethodTable} is not an address: write it as 0x and hexadecimal digits.", nameof(options));
        }

        if (options.Type is not null && options.MethodTable is not null)
        {
            throw new ArgumentException("Name a type or a method table, not both: a method table is one type already.", nameof(options));
        }

        if (options.Type is null && options.MethodTable is null && options.MinBytes <= 0)
        {
            throw new ArgumentException("Name a type, a method table, a minimum size above 0, or both: every object of every type is the whole heap.", nameof(options));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(options.MinBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
        if (options.MaxBytes is { } max && max < options.MinBytes)
        {
            throw new ArgumentException($"The largest size, {max} bytes, is below the smallest, {options.MinBytes} bytes.", nameof(options));
        }

        if (!Enum.IsDefined(options.Liveness) || options.Generation is ObjectGeneration.Unknown)
        {
            throw new ArgumentException("The liveness or the part of the heap is not one this version knows.", nameof(options));
        }
    }

    /// <summary>Whether two options ask for the same objects, whatever the page.</summary>
    internal bool SameObjects(ObjectListOptions other) =>
        string.Equals(Type, other.Type, StringComparison.Ordinal) && MethodTableAddress == other.MethodTableAddress && MinBytes == other.MinBytes &&
        MaxBytes == other.MaxBytes && Liveness == other.Liveness && Generation == other.Generation;
}

/// <summary>
/// The objects of one type or method table of a dump, or of every type from a size on, found once, from which reports of
/// different pages are listed: an engine keeps it while its dump is open, so that a host pages through it without
/// walking the heap again. The objects are memory-mapped when many (<see cref="LargeArray{T}"/>), so listing a type
/// with tens of millions of objects does not take the process's memory; dispose the list to release them.
/// </summary>
public sealed class ObjectList : IDisposable
{
    // Null when the heap was not measured.
    private readonly ClrHeap? _heap;
    private readonly LargeArray<ListedObject> _objects;
    private readonly string[] _methodTables;
    private readonly int _kept;
    private readonly long _total;
    private readonly long _bytes;

    private ObjectList(DumpSummary dump, OutcomeReason? reason, ObjectListOptions query, ClrHeap? heap, ObjectCollector? objects, string[] methodTables, LiveHeapTotals? heapTotals, double totalMs)
    {
        _methodTables = methodTables;
        Dump = dump;
        Reason = reason;
        Query = query with { Skip = 0, Top = 0 };
        _heap = heap;
        (_objects, _kept) = objects?.TakeSorted() ?? (LargeArray<ListedObject>.Create(0), 0);
        _total = objects?.Count ?? 0;
        _bytes = objects?.Bytes ?? 0;
        HeapTotals = heapTotals;
        TotalMs = totalMs;
    }

    /// <summary>The full name of the type listed; null for every type, or a method table.</summary>
    public string? Type => Query.Type;

    /// <summary>The size from which objects are listed, in bytes.</summary>
    public long MinBytes => Query.MinBytes;

    private ObjectListOptions Query { get; }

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
        Take(session, new ObjectListOptions { Type = type, MinBytes = minBytes }, keep: null, counted: null, cancellationToken);

    /// <summary>
    /// Finds the objects <paramref name="options"/> ask for, whatever their page, keeping only the
    /// <paramref name="keep"/> largest when it is set, and hands what the walk from the roots counted to
    /// <paramref name="counted"/>. Live objects of the whole heap are kept as the walk from the roots reaches them; any
    /// others need a walk of every segment besides.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="options"/> are not valid.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    internal static ObjectList Take(DumpSession session, ObjectListOptions options, int? keep, Action<LiveCount>? counted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ObjectListOptions.Validate(options);
        long start = Stopwatch.GetTimestamp();
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new(dump, shortfall, options, null, null, [], null, RetainedAnalysis.Elapsed(start));
        }

        // The same walk as the type report's census, so that the type's objects add up to its count and bytes there.
        string? type = options.Type;
        ulong? methodTable = options.MethodTableAddress;
        Func<ClrType, bool> collect = type is not null ? t => string.Equals(t.DisplayName ?? HeapGraph.UnknownType, type, StringComparison.Ordinal)
            : methodTable is { } wanted ? t => t.MethodTable == wanted
            : static _ => true;
        ulong maxSize = options.MaxBytes is { } max ? (ulong)max : ulong.MaxValue;
        bool fromRoots = options.Liveness == Liveness.Live && options.Generation is null;
        ClrHeap heap = session.Runtime!.Heap;
        using var objects = new ObjectCollector(keep);
        HashSet<ulong> listedTypes = [];
        ClrType? lastType = null;
        void Pick(ulong address, ulong size, ClrType listed, bool live)
        {
            if (size > maxSize)
            {
                return;
            }

            if (!ReferenceEquals(listed, lastType))
            {
                listedTypes.Add(listed.MethodTable);
                lastType = listed;
            }

            objects.Add(address, size, live);
        }

        HeapGraph graph = fromRoots
            ? new HeapGraph(session.Runtime!, cancellationToken, takeCensus: true, collect, (ulong)options.MinBytes, (address, size, listed, _) => Pick(address, size, listed, live: true), session)
            : new HeapGraph(session.Runtime!, cancellationToken, takeCensus: true, session: session);
        LiveCount live = LiveCount.Of(dump, graph, start);
        counted?.Invoke(live);
        if (!fromRoots)
        {
            Walk(heap, graph, options, collect, Pick, cancellationToken);
        }

        string[] methodTables = type is null && methodTable is null ? [] : [.. listedTypes.Order().Select(Hex.Address)];
        return new(dump, live.Shortfall, options, heap, objects, methodTables, live.Totals, RetainedAnalysis.Elapsed(start));
    }

    private static void Walk(ClrHeap heap, HeapGraph graph, ObjectListOptions options, Func<ClrType, bool> collect, Action<ulong, ulong, ClrType, bool> pick, CancellationToken cancellationToken)
    {
        Dictionary<ulong, bool> collects = [];
        foreach (HeapObjectWalk.Item item in HeapObjectWalk.Of(heap, options.Generation, cancellationToken))
        {
            if (item.Object is not { Type: { IsFree: false } type } obj)
            {
                continue;
            }

            ulong size = obj.Size;
            if (size < (ulong)options.MinBytes)
            {
                continue;
            }

            if (!collects.TryGetValue(type.MethodTable, out bool wanted))
            {
                collects.Add(type.MethodTable, wanted = collect(type));
            }

            bool live = graph.IsLive(obj.Address);
            if (wanted && options.Liveness switch { Liveness.Live => live, Liveness.Dead => !live, _ => true })
            {
                pick(obj.Address, size, type, live);
            }
        }
    }

    /// <summary>Whether this list holds the objects <paramref name="options"/> ask for, on the page they ask for.</summary>
    public bool Holds(ObjectListOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Query.SameObjects(options) && (_kept == _total || (options.Top > 0 && (long)options.Skip + options.Top <= _kept));
    }

    /// <summary>The report of this list with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentException">
    /// <paramref name="options"/> ask for other objects, or for objects past those the list kept, or a limit in them is
    /// negative.
    /// </exception>
    public ObjectListReport Report(ObjectListOptions options)
    {
        ObjectListOptions.Validate(options);
        if (!Holds(options))
        {
            throw new ArgumentException(
                $"This list holds the {_kept} largest objects of {Type ?? Query.MethodTable ?? "every type"} from {MinBytes} bytes, not those of {options.Type ?? options.MethodTable ?? "every type"} from {options.MinBytes} bytes that the options ask for.", nameof(options));
        }

        int skip = (int)Math.Min(options.Skip, _total);
        int count = (int)(options.Top == 0 ? _total - skip : Math.Min(options.Top, _total - skip));
        return new ObjectListReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = Dump,
            Status = RetainedAnalysis.StatusOf(Dump, Reason),
            ReasonCode = Reason,
            Type = Type,
            MinBytes = MinBytes,
            MaxBytes = Query.MaxBytes,
            MethodTable = Query.MethodTableAddress is { } methodTable ? Hex.Address(methodTable) : null,
            Liveness = Query.Liveness,
            Generation = Query.Generation,
            Heap = HeapTotals,
            Objects = _heap is null ? null : new LiveObjectList(_total, _bytes, skip, skip + count < _total, Describe(_heap, skip, count), _methodTables),
            Timing = new ObjectListTiming(TotalMs),
        };
    }

    /// <summary>Releases the memory-mapped objects.</summary>
    public void Dispose() => ((IDisposable)_objects).Dispose();

    private HeapObject[] Describe(ClrHeap heap, int skip, int count)
    {
        ReadOnlySpan<ListedObject> objects = _objects.Span.Slice(skip, count);
        var described = new HeapObject[objects.Length];
        for (int i = 0; i < objects.Length; i++)
        {
            ListedObject listed = objects[i];
            ulong address = listed.Address;
            ObjectGeneration? generation = heap.GetSegmentByAddress(address) is { } segment ? ObjectReader.Generation(segment, address) : null;
            described[i] = new HeapObject(Hex.Address(address), Type ?? heap.GetObjectType(address)?.DisplayName ?? HeapGraph.UnknownType, checked((long)listed.Size), generation)
            {
                Live = listed.Live,
            };
        }

        return described;
    }
}

/// <summary>
/// An object listed: its address, its size, and whether a root reaches it. Objects are aligned to the pointer size, so
/// the lowest bit of the address is free to hold whether the object is live, and a listed object takes 16 bytes.
/// </summary>
internal readonly struct ListedObject(ulong address, ulong size, bool live)
{
    private readonly ulong _addressAndLive = address | (live ? 1UL : 0UL);

    public ulong Address => _addressAndLive & ~1UL;

    public ulong Size { get; } = size;

    public bool Live => (_addressAndLive & 1) != 0;
}

/// <summary>
/// The objects a walk of the heap picks for an <see cref="ObjectList"/>: every one, or only the largest when a page of
/// them is all that is needed, and how many there were and their bytes either way. Many objects are memory-mapped.
/// </summary>
internal sealed class ObjectCollector(int? keep) : IDisposable
{
    // Every object, or a heap of the largest with the one that would be dropped next at its root.
    private readonly LargeList<ListedObject> _objects = new();

    /// <summary>Number of objects picked.</summary>
    public long Count { get; private set; }

    /// <summary>Bytes of the objects picked.</summary>
    public long Bytes { get; private set; }

    public void Add(ulong address, ulong size, bool live)
    {
        Count++;
        Bytes += (long)size;
        var listed = new ListedObject(address, size, live);
        if (keep is not { } limit || _objects.Count < limit)
        {
            _objects.Add(listed);
            if (keep is not null)
            {
                SiftUp(_objects.Span, _objects.Count - 1);
            }
        }
        else if (limit > 0 && Before(listed, _objects[0]))
        {
            _objects[0] = listed;
            SiftDown(_objects.Span, 0);
        }
    }

    /// <summary>Hands over the objects kept, largest first, then by address, and how many there are; the collector is left empty.</summary>
    public (LargeArray<ListedObject> Objects, int Count) TakeSorted()
    {
        int count = _objects.Count;
        LargeArray<ListedObject> objects = _objects.Detach();
        objects.Span[..count].Sort(static (a, b) => Before(a, b) ? -1 : Before(b, a) ? 1 : 0);
        return (objects, count);
    }

    public void Dispose() => _objects.Dispose();

    // The order of a list: larger first, then lower addresses.
    private static bool Before(ListedObject a, ListedObject b) =>
        a.Size != b.Size ? a.Size > b.Size : a.Address < b.Address;

    // A binary heap whose root is the object that comes last in the list's order.
    private static void SiftUp(Span<ListedObject> heap, int index)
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

    private static void SiftDown(Span<ListedObject> heap, int index)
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
