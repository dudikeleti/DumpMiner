// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Diff;
using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>
/// The live objects of a dump's heap by type, most bytes first, as <c>dumpminer types --json</c> writes it.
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
    /// but another runtime could not be opened; failed when the heap was not measured, with <see cref="ReasonCode"/>
    /// saying why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Which types are listed.</summary>
    public required TypeThresholds Thresholds { get; init; }

    /// <summary>The live heap; null when it was not measured.</summary>
    public required LiveHeapTotals? Heap { get; init; }

    /// <summary>The types listed; null when the heap was not measured.</summary>
    public required LiveTypes? Types { get; init; }

    /// <summary>How long it took. Not deterministic: ignore it when comparing reports.</summary>
    public required TypeTiming Timing { get; init; }

    /// <summary>Counts the live objects of an open dump by type.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">Which types to list.</param>
    /// <param name="cancellationToken">Cancels the walk of the heap.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static TypeReport Read(DumpSession session, TypeOptions options, CancellationToken cancellationToken = default)
    {
        TypeOptions.Validate(options);
        return TypeCensus.Take(session, cancellationToken).Report(options);
    }
}

/// <summary>Which types a <see cref="TypeReport"/> lists.</summary>
/// <param name="Top">Most types listed; 0 for all.</param>
/// <param name="MinBytes">Fewest bytes of live objects for a type to be listed.</param>
/// <param name="NameContains">Text that a listed type's full name contains, ignoring case; null for every type.</param>
public sealed record TypeThresholds(int Top, long MinBytes, string? NameContains);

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

/// <summary>The live objects of one type.</summary>
/// <param name="Type">The full type name, as the dump names it; types of the same name in several application domains or load contexts add up.</param>
/// <param name="Count">Number of live objects.</param>
/// <param name="Bytes">Bytes of the live objects, each counted by its own size only.</param>
public sealed record LiveType(string Type, long Count, long Bytes);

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

    internal static void Validate(TypeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MinBytes);
    }
}

/// <summary>
/// The live objects of a dump by type, counted once, from which reports with different options are listed: an engine
/// keeps it while its dump is open, so that a host pages through it without walking the heap again.
/// </summary>
public sealed class TypeCensus
{
    private readonly LiveType[] _types;

    private TypeCensus(DumpSummary dump, OutcomeReason? reason, LiveType[] types, LiveHeapTotals? heap, double totalMs)
    {
        Dump = dump;
        Reason = reason;
        _types = types;
        Heap = heap;
        TotalMs = totalMs;
    }

    private DumpSummary Dump { get; }

    private OutcomeReason? Reason { get; }

    private LiveHeapTotals? Heap { get; }

    private double TotalMs { get; }

    /// <summary>Walks the heap of an open dump and counts its live objects by type.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static TypeCensus Take(DumpSession session, CancellationToken cancellationToken = default) => Take(session, counted: null, cancellationToken);

    /// <summary>As <see cref="Take(DumpSession, CancellationToken)"/>, and hands what the walk counted to <paramref name="counted"/>.</summary>
    internal static TypeCensus Take(DumpSession session, Action<LiveCount>? counted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        long start = Stopwatch.GetTimestamp();
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new(dump, shortfall, [], null, RetainedAnalysis.Elapsed(start));
        }

        LiveCount live = LiveCount.Of(dump, new HeapGraph(session.Runtime!, cancellationToken, takeCensus: true), start);
        counted?.Invoke(live);
        return Of(live);
    }

    /// <summary>The census of the live objects that a walk of a dump's heap counted.</summary>
    internal static TypeCensus Of(LiveCount live)
    {
        LiveType[] types = [.. live.Heap.Types
            .Select(static t => new LiveType(t.Key, t.Value.Count, t.Value.Bytes))
            .OrderByDescending(static t => t.Bytes)
            .ThenBy(static t => t.Type, StringComparer.Ordinal)];
        return new(live.Dump, null, types, live.Totals, live.TotalMs);
    }

    /// <summary>The report of this census with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    public TypeReport Report(TypeOptions options)
    {
        TypeOptions.Validate(options);
        string? contains = string.IsNullOrEmpty(options.NameContains) ? null : options.NameContains;
        LiveType[] matching = [.. _types.Where(t => t.Bytes >= options.MinBytes && (contains is null || t.Type.Contains(contains, StringComparison.OrdinalIgnoreCase)))];
        List<LiveType> listed = ListPage.Take(matching, options.Skip, options.Top, out ListPage page);
        return new TypeReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = Dump,
            Status = RetainedAnalysis.StatusOf(Dump, measured: Heap is not null),
            ReasonCode = Reason,
            Thresholds = new TypeThresholds(options.Top, options.MinBytes, contains),
            Heap = Heap,
            Types = Heap is null ? null : new LiveTypes(page.Total, page.Skip, page.Truncated, listed),
            Timing = new TypeTiming(TotalMs),
        };
    }
}
