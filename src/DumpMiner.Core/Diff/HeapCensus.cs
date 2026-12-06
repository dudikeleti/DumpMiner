// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;

namespace DumpMiner.Diff;

/// <summary>
/// The live objects of each type in one dump, or why they could not be counted: what <see cref="DumpDiff"/> compares.
/// A host that keeps each dump in its own engine process takes a census there and compares them in one place. Its JSON
/// is not a published format: it passes only between processes of the same build. It gets a schema when something keeps
/// censuses from one run to the next.
/// </summary>
/// <param name="Dump">What the dump contains.</param>
/// <param name="ProcessId">The ID of the dumped process; null when the dump does not record it.</param>
/// <param name="Heap">The live objects; null when the dump was not compared.</param>
/// <param name="Reason">Why the dump was not compared; null when it was.</param>
/// <param name="Note">Why the dump was not compared, or what its count misses, as sentences; null when there is nothing to say.</param>
/// <param name="ElapsedMs">Milliseconds spent counting the dump, and opening it when the census opened it.</param>
public sealed record HeapCensus(DumpSummary Dump, int? ProcessId, LiveHeap? Heap, NotComparedReason? Reason, string? Note, long ElapsedMs)
{
    /// <summary>Opens a dump and counts its live objects by type.</summary>
    /// <param name="dumpPath">The dump.</param>
    /// <param name="options">How to open it.</param>
    /// <param name="cancellationToken">Cancels the census.</param>
    /// <exception cref="FileNotFoundException">The dump does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a dump that can be read.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static HeapCensus Take(string dumpPath, DumpOpenOptions options, CancellationToken cancellationToken)
    {
        long start = Stopwatch.GetTimestamp();
        using DumpSession session = DumpSession.Open(dumpPath, options, cancellationToken);
        return Take(session, start, cancellationToken);
    }

    /// <summary>Counts the live objects of an open dump by type.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="cancellationToken">Cancels the census.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static HeapCensus Take(DumpSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return Take(session, Stopwatch.GetTimestamp(), cancellationToken);
    }

    private static HeapCensus Take(DumpSession session, long start, CancellationToken cancellationToken)
    {
        DumpSummary summary = session.Summary with { SymbolNotes = session.SymbolNotes };
        int? processId = session.Target.DataReader.ProcessId is > 0 and var id ? id : null;
        HeapCensus NotCompared(NotComparedReason reason, string note) => new(summary, processId, null, reason, note, Elapsed(start));

        if (session.Runtime is not { } runtime)
        {
            string why = summary.Runtimes.FirstOrDefault(r => r.Error is not null)?.Error is { } error
                ? $"No .NET runtime in it could be opened: {error}"
                : "It holds no .NET runtime.";
            return NotCompared(NotComparedReason.NoRuntime, $"It was not compared. {why}");
        }

        HeapState heap = HeapState.Of(summary);
        if (heap.Shortfall(HeapAccess.Objects) is { } shortfall)
        {
            string remedy = heap.Remedy(shortfall) is { } text ? " " + text : string.Empty;
            return NotCompared(NotComparedReason.HeapNotInDump, $"It was not compared because {heap.Explain(shortfall)}.{remedy}");
        }

        HeapGraph graph;
        try
        {
            graph = new HeapGraph(runtime, cancellationToken, takeCensus: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return NotCompared(NotComparedReason.HeapWalkFailed, $"It was not compared because its heap could not be walked: {ex.GetType().Name}: {ex.Message}");
        }

        Dictionary<string, TypeTotal> types = new(StringComparer.Ordinal);
        foreach (TypeTally tally in graph.Census!)
        {
            ref TypeTotal total = ref CollectionsMarshal.GetValueRefOrAddDefault(types, tally.Type.Name ?? HeapGraph.UnknownType, out _);
            total = new(total.Count + tally.Count, total.Bytes + tally.Bytes);
        }

        int unscanned = graph.UnscannedThreads.Count;
        string? gap = unscanned == 0
            ? null
            : $"{HeapFindings.Count(unscanned)} thread {(unscanned == 1 ? "stack is" : "stacks are")} not in the dump, so objects only {(unscanned == 1 ? "it holds were" : "they hold were")} not counted.";
        return new(summary, processId, new LiveHeap(types, graph.LiveObjects, graph.LiveBytes, unscanned), null, gap, Elapsed(start));
    }

    private static long Elapsed(long start) => (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
}

/// <summary>The live objects of one dump.</summary>
/// <param name="Types">Live objects by full type name.</param>
/// <param name="Objects">Number of live objects.</param>
/// <param name="Bytes">Bytes of the live objects.</param>
/// <param name="UnscannedStacks">Threads whose stacks are not in the dump.</param>
public sealed record LiveHeap(IReadOnlyDictionary<string, TypeTotal> Types, long Objects, long Bytes, int UnscannedStacks);

/// <summary>The live objects of one type in one dump.</summary>
/// <param name="Count">Number of live objects.</param>
/// <param name="Bytes">Bytes of the live objects.</param>
public readonly record struct TypeTotal(long Count, long Bytes);
