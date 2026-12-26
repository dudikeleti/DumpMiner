// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The exception objects of a dump's heap, live or garbage, as <c>dumpminer exceptions --json</c> writes it. An exception
/// that was thrown, caught and dropped stays on the heap until a collection of its generation frees it, so the garbage
/// ones tell what went wrong shortly before the dump.
/// </summary>
public sealed record ExceptionListReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the heap was walked and every runtime in the dump was opened; partial when the heap was walked but
    /// another runtime could not be opened, or a damaged dump lost part of the heap, so exceptions can be missing; failed when
    /// it was not walked. <see cref="ReasonCode"/> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not walked, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The exception objects by type, filters left out, most first; empty when the heap was not walked.</summary>
    public required IReadOnlyList<ExceptionTypeCount> Types { get; init; }

    /// <summary>
    /// The exceptions that pass the filters: those threads are throwing first, then live ones, then garbage, each by
    /// address; null when the heap was not walked.
    /// </summary>
    public required HeapExceptionList? Exceptions { get; init; }

    /// <summary>How long it took. Not deterministic: ignore it when comparing reports.</summary>
    public required ObjectListTiming Timing { get; init; }

    /// <summary>Lists the exception objects of an open dump's heap.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">Which exceptions to list.</param>
    /// <param name="cancellationToken">Cancels the walks of the heap.</param>
    /// <exception cref="ArgumentException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ExceptionListReport Read(DumpSession session, ExceptionListOptions options, CancellationToken cancellationToken = default) =>
        HeapExceptions.Take(session, cancellationToken).Report(options);
}

/// <summary>How many exception objects of one type the heap holds.</summary>
/// <param name="Type">Full name of the type.</param>
/// <param name="Count">Number of its objects.</param>
/// <param name="Live">Number of them that are live.</param>
public sealed record ExceptionTypeCount(string Type, int Count, int Live);

/// <summary>Exception objects of the heap.</summary>
/// <param name="Total">Number of exceptions that pass the filters.</param>
/// <param name="Skip">Number of exceptions before <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether exceptions follow <see cref="Items"/>.</param>
/// <param name="Items">The exceptions.</param>
public sealed record HeapExceptionList(int Total, int Skip, bool Truncated, IReadOnlyList<ExceptionEntry> Items);

/// <summary>An exception object of the heap.</summary>
public sealed record ExceptionEntry
{
    /// <summary>Where it starts; <c>object</c> shows it whole, with its inner exceptions and stack.</summary>
    public required string Address { get; init; }

    /// <summary>Full name of its type.</summary>
    public required string Type { get; init; }

    /// <summary>Its message; null when it has none or the dump does not contain it.</summary>
    public required string? Message { get; init; }

    /// <summary>Its HRESULT.</summary>
    public required int HResult { get; init; }

    /// <summary>Whether a root still reaches it; a garbage exception was dropped and waits to be collected.</summary>
    public required bool Live { get; init; }

    /// <summary>The part of the heap it is in; null when the dump does not say.</summary>
    public required ObjectGeneration? Generation { get; init; }

    /// <summary>The thread that is throwing it, as the runtime records it; null when no thread is.</summary>
    public required ThreadRef? Thread { get; init; }

    /// <summary>
    /// The innermost frame of the stack it was thrown through: where it was thrown. Null when it was never thrown, or
    /// its stack trace is not in the dump.
    /// </summary>
    public required Frame? ThrowSite { get; init; }

    /// <summary>Number of frames of the stack it was thrown through; 0 when it was never thrown.</summary>
    public required int FrameCount { get; init; }

    /// <summary>
    /// The method that threw it first, by the part of its stack that it has as text: .NET 11 keeps the stack of a static
    /// constructor's exception so. Null when there is no such text; <c>dumpminer object</c> shows it whole.
    /// </summary>
    public string? KeptThrowSite { get; init; }

    /// <summary>The address of its inner exception; null when it has none.</summary>
    public required string? InnerException { get; init; }
}

/// <summary>Which exceptions an <see cref="ExceptionListReport"/> lists.</summary>
public sealed record ExceptionListOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>Only exceptions whose type has this full name; every type when null.</summary>
    public string? Type { get; init; }

    /// <summary>Only live exceptions.</summary>
    public bool LiveOnly { get; init; }

    /// <summary>Number of exceptions to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most exceptions listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(ExceptionListOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
    }
}

/// <summary>
/// The exception objects of a dump's heap, found once, from which reports with different filters and pages are listed:
/// an engine keeps it while its dump is open.
/// </summary>
public sealed class HeapExceptions
{
    private readonly DumpSummary _dump;
    private readonly OutcomeReason? _reason;
    private readonly List<ExceptionEntry> _exceptions;
    private readonly double _totalMs;

    private HeapExceptions(DumpSummary dump, OutcomeReason? reason, List<ExceptionEntry> exceptions, double totalMs) =>
        (_dump, _reason, _exceptions, _totalMs) = (dump, reason, exceptions, totalMs);

    /// <summary>Finds the exception objects of an open dump's heap and which of them are live.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="cancellationToken">Cancels the walks of the heap.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static HeapExceptions Take(DumpSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        long start = Stopwatch.GetTimestamp();
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new HeapExceptions(dump, shortfall, [], RetainedAnalysis.Elapsed(start));
        }

        ClrRuntime runtime = session.Runtime!;
        var graph = new HeapGraph(runtime, cancellationToken, session: session);
        Dictionary<ulong, ClrThread> throwing = Throwing(runtime);
        List<(ulong Address, ExceptionEntry Exception)> exceptions = [];
        ClrHeap heap = runtime.Heap;
        var instances = new HeapInstances(heap, pastFailures: true, cancellationToken, InstanceKind.Exception);
        foreach (ClrObject obj in instances.Of(InstanceKind.Exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (obj.AsException() is { } exception && heap.GetSegmentByAddress(obj.Address) is { } segment)
            {
                exceptions.Add((obj.Address, Describe(exception, session.Dac, segment, graph.IsLive(obj.Address), throwing.GetValueOrDefault(obj.Address) is { } thread ? ClrMapping.Thread(thread) : null)));
            }
        }

        exceptions.Sort(static (a, b) =>
            (a.Exception.Thread is null).CompareTo(b.Exception.Thread is null) is not 0 and var thrown ? thrown
            : b.Exception.Live.CompareTo(a.Exception.Live) is not 0 and var live ? live
            : a.Address.CompareTo(b.Address));
        return new HeapExceptions(dump, HeapDamage.Shortfall(heap, instances, graph), [.. exceptions.Select(static e => e.Exception)], RetainedAnalysis.Elapsed(start));
    }

    /// <summary>The threads that are throwing an exception, by the address of the exception.</summary>
    internal static Dictionary<ulong, ClrThread> Throwing(ClrRuntime runtime)
    {
        Dictionary<ulong, ClrThread> throwing = [];
        foreach (ClrThread thread in runtime.Threads)
        {
            if (thread.IsAlive && thread.LastThrown is { } current)
            {
                throwing.TryAdd(current.Address, thread);
            }
        }

        if (ExceptionTracker.TryRead(runtime) is { } dispatched)
        {
            foreach (ClrThread thread in runtime.Threads)
            {
                if (dispatched.GetValueOrDefault(thread.Address) is { Object: not 0 and var address })
                {
                    throwing.TryAdd(address, thread);
                }
            }
        }

        return throwing;
    }

    /// <summary>The report of these exceptions with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentException">A limit in <paramref name="options"/> is negative.</exception>
    public ExceptionListReport Report(ExceptionListOptions options)
    {
        ExceptionListOptions.Validate(options);
        bool walked = RetainedAnalysis.IsMeasured(_reason);
        List<ExceptionEntry> kept = [.. _exceptions.Where(e => (!options.LiveOnly || e.Live) && (options.Type is null || string.Equals(e.Type, options.Type, StringComparison.Ordinal)))];
        ListPage page = ListPage.Of(kept.Count, options.Skip, options.Top);
        return new ExceptionListReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = _dump,
            Status = RetainedAnalysis.StatusOf(_dump, _reason),
            ReasonCode = _reason,
            Types =
            [
                .. _exceptions.GroupBy(e => e.Type, StringComparer.Ordinal)
                    .Select(g => new ExceptionTypeCount(g.Key, g.Count(), g.Count(e => e.Live)))
                    .OrderByDescending(t => t.Count).ThenBy(t => t.Type, StringComparer.Ordinal),
            ],
            Exceptions = walked ? new HeapExceptionList(page.Total, page.Skip, page.Truncated, kept.GetRange(page.Skip, page.Count)) : null,
            Timing = new ObjectListTiming(_totalMs),
        };
    }

    private static ExceptionEntry Describe(ClrException exception, DacProcess? dac, ClrSegment segment, bool live, ThreadRef? thread)
    {
        Frame? throwSite = null;
        int frames = 0;
        foreach (ExceptionFrame frame in ExceptionStack.Read(exception, dac))
        {
            if (frame.Mapped is not { } mapped)
            {
                continue;
            }

            throwSite ??= mapped;
            if (++frames >= ClrMapping.MaxStackDepth)
            {
                break;
            }
        }

        return new ExceptionEntry
        {
            Address = Hex.Address(exception.Address),
            Type = exception.Type.DisplayName ?? HeapGraph.UnknownType,
            Message = exception.Message,
            HResult = exception.HResult,
            Live = live,
            Generation = ObjectReader.Generation(segment, exception.Address),
            Thread = thread,
            ThrowSite = throwSite,
            FrameCount = frames,
            KeptThrowSite = KeptStacks.Read(exception)?.ThrownIn,
            InnerException = exception.Inner is { } inner ? Hex.Address(inner.Address) : null,
        };
    }
}
