// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Diff;
using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>
/// The objects of a dump's heap by type, most bytes first, as <c>dumpminer types --json</c> writes it: the live ones by
/// default, or the dead ones or all of them, in every part of the heap or one, by type name or by method table.
/// </summary>
public sealed record TypeReport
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

    /// <summary>Which types are listed.</summary>
    public required TypeThresholds Thresholds { get; init; }

    /// <summary>The live heap; null when it was not measured.</summary>
    public required LiveHeapTotals? Heap { get; init; }

    /// <summary>The types listed; null when the heap was not measured.</summary>
    public required LiveTypes? Types { get; init; }

    /// <summary>
    /// Every object of the part of the heap listed (<see cref="TypeThresholds.Generation"/>, or the whole heap), live and
    /// dead, and the free space between them, as a walk of its segments finds them; null when only the live objects of
    /// the whole heap were counted, or the heap was not measured.
    /// </summary>
    public HeapTally? AllObjects { get; init; }

    /// <summary>How long it took. Not deterministic: ignore it when comparing reports.</summary>
    public required TypeTiming Timing { get; init; }

    /// <summary>Counts the objects of an open dump by type.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">Which objects to count and which types to list.</param>
    /// <param name="cancellationToken">Cancels the walk of the heap.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static TypeReport Read(DumpSession session, TypeOptions options, CancellationToken cancellationToken = default)
    {
        TypeOptions.Validate(options);
        return TypeCensus.Take(session, options.NeedsWalk, counted: null, cancellationToken).Report(options);
    }
}

/// <summary>Which objects a <see cref="TypeReport"/> counts and which types it lists.</summary>
/// <param name="Top">Most types listed; 0 for all.</param>
/// <param name="MinBytes">Fewest bytes of the objects counted for a type to be listed.</param>
/// <param name="NameContains">Text that a listed type's full name contains, ignoring case; null for every type.</param>
public sealed record TypeThresholds(int Top, long MinBytes, string? NameContains)
{
    /// <summary>Which objects are counted: live by default, as in documents that do not say.</summary>
    public Liveness Liveness { get; init; }

    /// <summary>The part of the heap whose objects are counted; null for the whole heap.</summary>
    public ObjectGeneration? Generation { get; init; }

    /// <summary>
    /// Whether each type is listed once per method table, with the module that defines it, rather than once per name:
    /// types of the same name in several application domains or load contexts, such as a plugin loaded twice, are
    /// then told apart, as SOS's <c>dumpheap -stat</c> lists them.
    /// </summary>
    public bool ByMethodTable { get; init; }
}

/// <summary>The live objects of a heap: those that a static or thread-static field, a GC handle, a thread's stack or the finalization queue keeps alive.</summary>
/// <param name="LiveObjects">Number of live objects.</param>
/// <param name="LiveBytes">Bytes of the live objects.</param>
/// <param name="TypeCount">Number of types that have live objects.</param>
/// <param name="UnscannedThreadStacks">
/// Live threads whose stack is not in the dump: objects that only their stacks referenced were not counted.
/// </param>
public sealed record LiveHeapTotals(long LiveObjects, long LiveBytes, int TypeCount, int UnscannedThreadStacks);

/// <summary>Types, most bytes first, then by name.</summary>
/// <param name="Total">Number of types that pass <see cref="TypeThresholds.MinBytes"/> and <see cref="TypeThresholds.NameContains"/>.</param>
/// <param name="Skip">Number of those types before the first of <see cref="Items"/>, in this order; at most <see cref="Total"/>.</param>
/// <param name="Truncated">
/// Whether types follow <see cref="Items"/>: <see cref="Skip"/> and the number of <see cref="Items"/> add up to less than
/// <see cref="Total"/>.
/// </param>
/// <param name="Items">The types.</param>
public sealed record LiveTypes(int Total, int Skip, bool Truncated, IReadOnlyList<LiveType> Items);

/// <summary>The objects of one type that a <see cref="TypeReport"/> counts: the live ones unless it says otherwise.</summary>
/// <param name="Type">
/// The full type name, as the dump names it; unless the report lists by method table, types of the same name in
/// several application domains or load contexts add up.
/// </param>
/// <param name="Count">Number of objects counted.</param>
/// <param name="Bytes">Bytes of the objects counted, each counted by its own size only.</param>
public sealed record LiveType(string Type, long Count, long Bytes)
{
    /// <summary>The type's method table, when the report lists by method table; otherwise null.</summary>
    public string? MethodTable { get; init; }

    /// <summary>
    /// File name of the module that defines the type, as <c>modules</c> lists it, when the report lists by method table
    /// and the runtime says; otherwise null.
    /// </summary>
    public string? Module { get; init; }

    /// <summary>The live objects of those counted, when the report counts live and dead ones; otherwise null.</summary>
    public ObjectTally? Live { get; init; }

    /// <summary>The dead objects of those counted, when the report counts live and dead ones; otherwise null.</summary>
    public ObjectTally? Dead { get; init; }
}

/// <summary>How long a type report took, in milliseconds.</summary>
/// <param name="TotalMs">From opening the heap to the census of its live objects.</param>
public sealed record TypeTiming(double TotalMs);

/// <summary>Which types to list in a <see cref="TypeReport"/>.</summary>
public sealed record TypeOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>Number of the types that pass the filters to leave out first, most bytes first.</summary>
    public int Skip { get; init; }

    /// <summary>Most types listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    /// <summary>Fewest bytes of live objects for a type to be listed.</summary>
    public long MinBytes { get; init; }

    /// <summary>Text that a listed type's full name contains, ignoring case; null for every type.</summary>
    public string? NameContains { get; init; }

    /// <summary>Which objects to count: the live ones by default.</summary>
    public Liveness Liveness { get; init; }

    /// <summary>The part of the heap whose objects to count; null for the whole heap.</summary>
    public ObjectGeneration? Generation { get; init; }

    /// <summary>Whether to list each type once per method table, with its module, rather than once per name.</summary>
    public bool ByMethodTable { get; init; }

    /// <summary>
    /// Whether these options need a walk of every segment besides the walk from the roots: anything but the live objects
    /// of the whole heap by name.
    /// </summary>
    internal bool NeedsWalk => Liveness != Liveness.Live || Generation is not null || ByMethodTable;

    internal static void Validate(TypeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MinBytes);
        if (!Enum.IsDefined(options.Liveness) || options.Generation is ObjectGeneration.Unknown)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The liveness or the part of the heap is not one this version knows.");
        }
    }
}

/// <summary>
/// The objects of a dump by type, counted once, from which reports with different options are listed: an engine keeps
/// it while its dump is open, so that a host pages through it without walking the heap again. Counted from the roots
/// only, it lists the live objects of the whole heap by name; with a walk of every segment, any objects.
/// </summary>
public sealed class TypeCensus
{
    private readonly LiveType[] _types;
    private readonly HeapTable? _table;

    private TypeCensus(DumpSummary dump, OutcomeReason? reason, LiveType[] types, HeapTable? table, LiveHeapTotals? heap, double totalMs)
    {
        Dump = dump;
        Reason = reason;
        _types = types;
        _table = table;
        Heap = heap;
        TotalMs = totalMs;
    }

    private DumpSummary Dump { get; }

    private OutcomeReason? Reason { get; }

    private LiveHeapTotals? Heap { get; }

    private double TotalMs { get; }

    /// <summary>Walks the heap of an open dump from its roots and counts its live objects by type.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static TypeCensus Take(DumpSession session, CancellationToken cancellationToken = default) => Take(session, walkSegments: false, counted: null, cancellationToken);

    /// <summary>
    /// As <see cref="Take(DumpSession, CancellationToken)"/>, then, when <paramref name="walkSegments"/> is set, walks every
    /// segment to count every object, live and dead, by method table and part of the heap; hands what the walk from
    /// the roots counted to <paramref name="counted"/>.
    /// </summary>
    internal static TypeCensus Take(DumpSession session, bool walkSegments, Action<LiveCount>? counted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        long start = Stopwatch.GetTimestamp();
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new(dump, shortfall, [], null, null, RetainedAnalysis.Elapsed(start));
        }

        var graph = new HeapGraph(session.Runtime!, cancellationToken, takeCensus: true, session: session);
        LiveCount live = LiveCount.Of(dump, graph, start);
        counted?.Invoke(live);
        HeapTable? table = walkSegments ? HeapTable.Take(session.Runtime!.Heap, graph, cancellationToken) : null;
        return Of(live, table, RetainedAnalysis.Elapsed(start));
    }

    /// <summary>The census of the live objects that a walk of a dump's heap counted.</summary>
    internal static TypeCensus Of(LiveCount live) => Of(live, table: null, live.TotalMs);

    private static TypeCensus Of(LiveCount live, HeapTable? table, double totalMs)
    {
        LiveType[] types = [.. live.Heap.Types
            .Select(static t => new LiveType(t.Key, t.Value.Count, t.Value.Bytes))
            .OrderByDescending(static t => t.Bytes)
            .ThenBy(static t => t.Type, StringComparer.Ordinal)];
        return new(live.Dump, live.Shortfall, types, table, live.Totals, totalMs);
    }

    /// <summary>Whether this census can list the report <paramref name="options"/> ask for.</summary>
    public bool Serves(TypeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return !options.NeedsWalk || _table is not null || Heap is null;
    }

    /// <summary>The report of this census with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">The options need a walk of every segment, which this census did not take.</exception>
    public TypeReport Report(TypeOptions options)
    {
        TypeOptions.Validate(options);
        if (!Serves(options))
        {
            throw new InvalidOperationException("These options count dead objects, one part of the heap or method tables, which a census taken from the roots alone does not hold.");
        }

        string? contains = string.IsNullOrEmpty(options.NameContains) ? null : options.NameContains;
        (LiveType[] all, HeapTally? tally) = Heap is null ? ([], null) : options.NeedsWalk ? Walked(_table!, options) : (_types, null);
        LiveType[] matching = [.. all.Where(t => t.Bytes >= options.MinBytes && (contains is null || t.Type.Contains(contains, StringComparison.OrdinalIgnoreCase)))];
        (List<LiveType> listed, ListPage page) = ListPage.Take(matching, options.Skip, options.Top);
        return new TypeReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = Dump,
            Status = RetainedAnalysis.StatusOf(Dump, Reason),
            ReasonCode = Reason,
            Thresholds = new TypeThresholds(options.Top, options.MinBytes, contains)
            {
                Liveness = options.Liveness,
                Generation = options.Generation,
                ByMethodTable = options.ByMethodTable,
            },
            Heap = Heap,
            Types = Heap is null ? null : new LiveTypes(page.Total, page.Skip, page.Truncated, listed),
            AllObjects = tally,
            Timing = new TypeTiming(TotalMs),
        };
    }

    // The types of a walk of every segment, by method table or by name, with the objects the options count.
    private static (LiveType[] Types, HeapTally Tally) Walked(HeapTable table, TypeOptions options)
    {
        (IReadOnlyDictionary<ulong, (ObjectTally Live, ObjectTally Dead)> byMethodTable, HeapTally tally) = table.Count(options.Generation);
        IEnumerable<(string Name, string? MethodTable, string? Module, ObjectTally Live, ObjectTally Dead)> rows = byMethodTable.Select(t =>
        {
            (string name, string? module) = table.TypeOf(t.Key) ?? (HeapGraph.UnknownType, null);
            return (name, (string?)Hex.Address(t.Key), module, t.Value.Live, t.Value.Dead);
        });
        if (!options.ByMethodTable)
        {
            rows = rows.GroupBy(r => r.Name, StringComparer.Ordinal).Select(g => (
                g.Key, (string?)null, (string?)null,
                new ObjectTally(g.Sum(r => r.Live.Count), g.Sum(r => r.Live.Bytes)),
                new ObjectTally(g.Sum(r => r.Dead.Count), g.Sum(r => r.Dead.Bytes))));
        }

        LiveType[] types = [.. rows
            .Select(r => (Row: r, Counted: options.Liveness switch
            {
                Liveness.Live => r.Live,
                Liveness.Dead => r.Dead,
                _ => new ObjectTally(r.Live.Count + r.Dead.Count, r.Live.Bytes + r.Dead.Bytes),
            }))
            .Where(r => r.Counted.Count > 0)
            .Select(r => new LiveType(r.Row.Name, r.Counted.Count, r.Counted.Bytes)
            {
                MethodTable = r.Row.MethodTable,
                Module = r.Row.Module,
                Live = options.Liveness == Liveness.All ? r.Row.Live : null,
                Dead = options.Liveness == Liveness.All ? r.Row.Dead : null,
            })
            .OrderByDescending(static t => t.Bytes)
            .ThenBy(static t => t.Type, StringComparer.Ordinal)
            .ThenBy(static t => t.MethodTable, StringComparer.Ordinal)];
        return (types, tally);
    }
}
