// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The objects of a dump's heap whose finalizers are still to run, as <c>dumpminer finalizer --json</c> writes it: those
/// the garbage collector found unreachable and queued for the finalizer thread, and those registered for finalization
/// that are still in use.
/// </summary>
public sealed record FinalizerQueueReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the queues were read and every runtime in the dump was opened; partial when the queues were read but
    /// another runtime could not be opened; failed when they were not read, with <see cref="ReasonCode"/> saying why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the queues were not read; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The thread that runs finalizers; null when the runtime names none.</summary>
    public required ThreadRef? FinalizerThread { get; init; }

    /// <summary>
    /// Number of objects queued for the finalizer thread: garbage whose finalizers have not run yet. They stay in memory,
    /// with everything they reference, until their finalizers run.
    /// </summary>
    public required long Ready { get; init; }

    /// <summary>
    /// Number of objects registered for finalization that are not queued: in use, or garbage that no collection of their
    /// generation has found yet. An object whose finalizer <c>GC.SuppressFinalize</c> turned off stays registered.
    /// </summary>
    public required long Registered { get; init; }

    /// <summary>The objects of both kinds by type, most objects first; empty when the queues were not read.</summary>
    public required IReadOnlyList<FinalizableType> Types { get; init; }

    /// <summary>
    /// The objects that pass the filters: the queued ones first, in the order the runtime's queue stores them, as SOS
    /// finalizequeue lists them (the finalizer thread takes the last one first, and those with a critical finalizer after
    /// all others), then the registered ones; null when the queues were not read.
    /// </summary>
    public required FinalizableObjectList? Objects { get; init; }

    /// <summary>Reads the finalization queues of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">Which objects to list.</param>
    /// <param name="cancellationToken">Cancels reading the queues.</param>
    /// <exception cref="ArgumentException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static FinalizerQueueReport Read(DumpSession session, FinalizerQueueOptions options, CancellationToken cancellationToken = default) =>
        FinalizationQueues.Take(session, cancellationToken).Report(options);
}

/// <summary>The objects of one type whose finalizers are still to run.</summary>
/// <param name="Type">Full name of the type.</param>
/// <param name="Ready">Number of its objects queued for the finalizer thread.</param>
/// <param name="Registered">Number of its objects registered for finalization and not queued.</param>
/// <param name="Bytes">Bytes of all those objects, each counted by its own size.</param>
public sealed record FinalizableType(string Type, long Ready, long Registered, long Bytes);

/// <summary>Objects whose finalizers are still to run.</summary>
/// <param name="Total">Number of objects that pass the filters.</param>
/// <param name="Skip">Number of objects before <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether objects follow <see cref="Items"/>.</param>
/// <param name="Items">The objects.</param>
public sealed record FinalizableObjectList(long Total, int Skip, bool Truncated, IReadOnlyList<FinalizableObject> Items);

/// <summary>An object whose finalizer is still to run.</summary>
public sealed record FinalizableObject
{
    /// <summary>Where it starts.</summary>
    public required string Address { get; init; }

    /// <summary>Full name of its type.</summary>
    public required string Type { get; init; }

    /// <summary>Its size in bytes, with its header.</summary>
    public required long Size { get; init; }

    /// <summary>The part of the heap it is in; null when the dump does not say.</summary>
    public required ObjectGeneration? Generation { get; init; }

    /// <summary>Whether it is queued for the finalizer thread rather than only registered.</summary>
    public required bool Ready { get; init; }
}

/// <summary>Which objects a <see cref="FinalizerQueueReport"/> lists.</summary>
public sealed record FinalizerQueueOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>Only objects queued for the finalizer thread.</summary>
    public bool ReadyOnly { get; init; }

    /// <summary>Only objects whose type has this full name; every type when null.</summary>
    public string? Type { get; init; }

    /// <summary>Number of objects to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most objects listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(FinalizerQueueOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
    }
}

/// <summary>
/// The finalization queues of a dump, read once, from which reports with different filters and pages are listed: an
/// engine keeps it while its dump is open.
/// </summary>
public sealed class FinalizationQueues
{
    private readonly DumpSummary _dump;
    private readonly OutcomeReason? _reason;
    private readonly ClrHeap? _heap;
    private readonly ThreadRef? _finalizer;

    // Queued objects first, in queue order, then registered ones; each with its type name and size.
    private readonly List<(ulong Address, string Type, ulong Size, bool Ready)> _objects;
    private readonly long _ready;

    private FinalizationQueues(DumpSummary dump, OutcomeReason? reason, ClrHeap? heap, ThreadRef? finalizer, List<(ulong, string, ulong, bool)> objects, long ready) =>
        (_dump, _reason, _heap, _finalizer, _objects, _ready) = (dump, reason, heap, finalizer, objects, ready);

    /// <summary>Reads the finalization queues of an open dump.</summary>
    /// <param name="session">The open dump; it stays open while the queue is used.</param>
    /// <param name="cancellationToken">Cancels reading the queues.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static FinalizationQueues Take(DumpSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new FinalizationQueues(dump, shortfall, null, null, [], 0);
        }

        ClrRuntime runtime = session.Runtime!;
        ClrHeap heap = runtime.Heap;
        List<(ulong, string, ulong, bool)> objects = [];
        HashSet<ulong> ready = [];
        foreach (ClrRoot root in heap.EnumerateFinalizerRoots())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (root.Object is { IsValid: true } obj && ready.Add(obj.Address))
            {
                objects.Add((obj.Address, obj.Type?.Name ?? HeapGraph.UnknownType, obj.Size, true));
            }
        }

        // The runtime's list of finalizable objects also holds the queued ones.
        foreach (ClrObject obj in heap.EnumerateFinalizableObjects())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (obj.IsValid && !ready.Contains(obj.Address))
            {
                objects.Add((obj.Address, obj.Type?.Name ?? HeapGraph.UnknownType, obj.Size, false));
            }
        }

        ThreadRef? finalizer = runtime.Threads.FirstOrDefault(t => t.IsFinalizer) is { } thread ? ClrMapping.Thread(thread) : null;
        return new FinalizationQueues(dump, null, heap, finalizer, objects, ready.Count);
    }

    /// <summary>The report of these queues with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentException">A limit in <paramref name="options"/> is negative.</exception>
    public FinalizerQueueReport Report(FinalizerQueueOptions options)
    {
        FinalizerQueueOptions.Validate(options);
        var kept = _objects.Where(o => (!options.ReadyOnly || o.Ready) && (options.Type is null || string.Equals(o.Type, options.Type, StringComparison.Ordinal))).ToList();
        ListPage page = ListPage.Of(kept.Count, options.Skip, options.Top);
        return new FinalizerQueueReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = _dump,
            Status = RetainedAnalysis.StatusOf(_dump, measured: _heap is not null),
            ReasonCode = _reason,
            FinalizerThread = _finalizer,
            Ready = _ready,
            Registered = _objects.Count - _ready,
            Types =
            [
                .. _objects.GroupBy(o => o.Type, StringComparer.Ordinal)
                    .Select(g => new FinalizableType(g.Key, g.LongCount(o => o.Ready), g.LongCount(o => !o.Ready), g.Sum(o => (long)o.Size)))
                    .OrderByDescending(t => t.Ready + t.Registered).ThenBy(t => t.Type, StringComparer.Ordinal),
            ],
            Objects = _heap is null ? null : new FinalizableObjectList(page.Total, page.Skip, page.Truncated, [.. kept.GetRange(page.Skip, page.Count).Select(Describe)]),
        };
    }

    private FinalizableObject Describe((ulong Address, string Type, ulong Size, bool Ready) o) => new()
    {
        Address = Hex.Address(o.Address),
        Type = o.Type,
        Size = checked((long)o.Size),
        Generation = _heap!.GetSegmentByAddress(o.Address) is { } segment ? ObjectReader.Generation(segment, o.Address) : null,
        Ready = o.Ready,
    };
}
