// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;

namespace DumpMiner.Diff;

/// <summary>Why a comparison leaves out a dump, known as soon as the dump is open.</summary>
/// <param name="Reason">Why, as a code.</param>
/// <param name="Because">Why, as a clause that fits after "because".</param>
/// <param name="Remedy">How to get a dump that can be compared, as a sentence; null when another dump would not help.</param>
public sealed record CompareShortfall(NotComparedReason Reason, string Because, string? Remedy);

/// <summary>
/// The live objects of each type in one dump and what keeps them alive, or why they could not be counted: what
/// <see cref="DumpDiff"/> compares.
/// A host that keeps each dump in its own engine process takes a census there and compares them in one place. Its JSON
/// is not a published format: it passes only between processes of the same build. It gets a schema when something keeps
/// censuses from one run to the next.
/// </summary>
/// <param name="Dump">What the dump contains.</param>
/// <param name="ProcessId">The ID of the dumped process; null when the dump does not record it.</param>
/// <param name="Heap">The live objects; null when the dump was not compared.</param>
/// <param name="Reason">Why the dump was not compared; null when it was.</param>
/// <param name="Note">
/// Why the dump was not compared, or what its count misses, such as owners that could not be measured, as sentences;
/// null when there is nothing to say.
/// </param>
/// <param name="ElapsedMs">Milliseconds spent counting the dump, and opening it when the census opened it.</param>
public sealed record HeapCensus(DumpSummary Dump, int? ProcessId, LiveHeap? Heap, NotComparedReason? Reason, string? Note, long ElapsedMs)
{
    /// <summary>Opens a dump and counts its live objects by type and by owner.</summary>
    /// <param name="dumpPath">The dump.</param>
    /// <param name="options">How to open it.</param>
    /// <param name="cancellationToken">Cancels the census.</param>
    /// <exception cref="FileNotFoundException">The dump does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a dump that can be read.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static HeapCensus Take(string dumpPath, DumpOpenOptions options, CancellationToken cancellationToken) =>
        Take(dumpPath, options, owners: true, cancellationToken);

    /// <summary>Opens a dump and counts its live objects by type, and by owner when <paramref name="owners"/> is set.</summary>
    /// <param name="dumpPath">The dump.</param>
    /// <param name="options">How to open it.</param>
    /// <param name="owners">Whether to measure owners too, which takes a second pass over the heap.</param>
    /// <param name="cancellationToken">Cancels the census.</param>
    /// <exception cref="FileNotFoundException">The dump does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a dump that can be read.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static HeapCensus Take(string dumpPath, DumpOpenOptions options, bool owners, CancellationToken cancellationToken)
    {
        long start = Stopwatch.GetTimestamp();
        using DumpSession session = DumpSession.Open(dumpPath, options, cancellationToken);
        return Take(session, owners, start, counted: null, measured: null, cancellationToken);
    }

    /// <summary>Counts the live objects of an open dump by type and by owner.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="cancellationToken">Cancels the census.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static HeapCensus Take(DumpSession session, CancellationToken cancellationToken) => Take(session, owners: true, cancellationToken);

    /// <summary>Counts the live objects of an open dump by type, and by owner when <paramref name="owners"/> is set.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="owners">Whether to measure owners too, which takes a second pass over the heap.</param>
    /// <param name="cancellationToken">Cancels the census.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static HeapCensus Take(DumpSession session, bool owners, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return Take(session, owners, Stopwatch.GetTimestamp(), counted: null, measured: null, cancellationToken);
    }

    /// <summary>
    /// As <see cref="Take(DumpSession, bool, CancellationToken)"/>, and hands what the walk counted to
    /// <paramref name="counted"/>, and the retained report of every owner and root to <paramref name="measured"/>.
    /// </summary>
    internal static HeapCensus Take(DumpSession session, bool owners, Action<LiveCount>? counted, Action<RetainedReport>? measured, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return Take(session, owners, Stopwatch.GetTimestamp(), counted, measured, cancellationToken);
    }

    /// <summary>
    /// Why a census would leave out an open dump, known before its heap is walked: no .NET runtime in it opened, or a
    /// walk of its heap can miss objects; null when the census would count it.
    /// </summary>
    /// <param name="summary">What the open dump contains.</param>
    public static CompareShortfall? Shortfall(DumpSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        if (!summary.Runtimes.Any(r => r.Error is null))
        {
            return new(NotComparedReason.NoRuntime, summary.Runtimes.Count == 0 ? "it holds no .NET runtime" : "no .NET runtime in it could be opened", null);
        }

        HeapState heap = HeapState.Of(summary);
        return heap.Shortfall(HeapAccess.Objects) is { } shortfall
            ? new(NotComparedReason.HeapNotInDump, heap.Explain(shortfall), heap.Remedy(shortfall, "To compare it"))
            : null;
    }

    /// <summary>The census of an open dump whose live objects a walk counted; without them when a damaged dump lost some.</summary>
    /// <param name="session">The open dump.</param>
    /// <param name="live">What the walk counted.</param>
    /// <param name="owners">The owners, when they were measured.</param>
    /// <param name="ownersMissing">Why owners were asked for but not measured, as a sentence; null when they were not asked for or were measured.</param>
    /// <param name="elapsedMs">Milliseconds spent counting the dump.</param>
    internal static HeapCensus Of(DumpSession session, LiveCount live, OwnerCensus? owners, string? ownersMissing, long elapsedMs)
    {
        if (live.Damage is { } damage)
        {
            return new(live.Dump, ProcessIdOf(session), null, NotComparedReason.DumpDamaged, $"It was not compared because {damage}. {DamageRemedy}", elapsedMs);
        }

        int unscanned = live.Heap.UnscannedStacks;
        string? gap = unscanned == 0
            ? null
            : $"{HeapFindings.Count(unscanned)} thread {(unscanned == 1 ? "stack is" : "stacks are")} not in the dump, so objects only {(unscanned == 1 ? "it holds were" : "they hold were")} not counted.";
        string? note = gap is null || ownersMissing is null ? gap ?? ownersMissing : $"{gap} {ownersMissing}";
        return new(live.Dump, ProcessIdOf(session), live.Heap with { Owners = owners }, null, note, elapsedMs);
    }

    private static HeapCensus Take(DumpSession session, bool owners, long start, Action<LiveCount>? counted, Action<RetainedReport>? measured, CancellationToken cancellationToken)
    {
        DumpSummary summary = session.Summary with { SymbolNotes = session.SymbolNotes };
        HeapCensus NotCompared(NotComparedReason reason, string note) => new(summary, ProcessIdOf(session), null, reason, note, Elapsed(start));

        if (session.Runtime is not { } runtime)
        {
            string why = summary.Runtimes.FirstOrDefault(r => r.Error is not null)?.Error is { } error
                ? $"No .NET runtime in it could be opened: {error}"
                : "It holds no .NET runtime.";
            return NotCompared(NotComparedReason.NoRuntime, $"It was not compared. {why}");
        }

        if (Shortfall(summary) is { } shortfall)
        {
            string remedy = shortfall.Remedy is { } text ? " " + text : string.Empty;
            return NotCompared(shortfall.Reason, $"It was not compared because {shortfall.Because}.{remedy}");
        }

        HeapGraph graph;
        try
        {
            graph = new HeapGraph(runtime, cancellationToken, takeCensus: true, session: session);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return NotCompared(NotComparedReason.HeapWalkFailed, OutOfResources.What(ex) is { } what
                ? $"It was not compared because DumpMiner ran out of {what} while it walked its heap, which is a limit of the machine, not a bug."
                : $"It was not compared because its heap could not be walked: {ex.GetType().Name}: {ex.Message}");
        }

        LiveCount live = LiveCount.Of(summary, graph, start);
        counted?.Invoke(live);

        if (live.Damage is not null)
        {
            return Of(session, live, owners: null, ownersMissing: null, Elapsed(start));
        }

        // The owners take a graph of the heap: more objects than it can number, no room for it in the temporary folder,
        // or ClrMD failing on a damaged part of the dump leaves this dump's owners out but keeps its types.
        RetainedReport? all = null;
        OwnerCensus? ownerCensus = null;
        string? ownersMissing = null;
        if (owners)
        {
            try
            {
                all = RetainedAnalysis.Measure(summary, graph, AllOwners, start, cancellationToken);
                ownerCensus = OwnerCensus.Of(all.Owners ?? throw new UnreachableException());
            }
            catch (Exception ex) when (ex is NotSupportedException or IOException or InvalidDataException || DumpSession.ClrMDFailure(ex) is not null || OutOfResources.What(ex) is not null)
            {
                all = null;
                ownersMissing = OutOfResources.What(ex) is { } what
                    ? $"What keeps its objects alive was not measured: DumpMiner ran out of {what}, which is a limit of the machine, not a bug."
                    : $"What keeps its objects alive was not measured: {DumpSession.ClrMDFailure(ex) ?? ex.Message}";
            }
        }

        if (all is not null)
        {
            measured?.Invoke(all);
        }

        return Of(session, live, ownerCensus, ownersMissing, Elapsed(start));
    }

    private static readonly string DamageRemedy = new HeapState(null, null).Remedy(OutcomeReason.DumpDamaged, "To compare it")!;

    private static int? ProcessIdOf(DumpSession session) => session.Target.DataReader.ProcessId is > 0 and var id ? id : null;

    private static readonly RetainedOptions AllOwners = new() { Top = 0, MinBytes = 0 };

    private static long Elapsed(long start) => (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
}

/// <summary>The live objects of one dump.</summary>
/// <param name="Types">Live objects by full type name.</param>
/// <param name="Objects">Number of live objects.</param>
/// <param name="Bytes">Bytes of the live objects.</param>
/// <param name="UnscannedStacks">Threads whose stacks are not in the dump.</param>
/// <param name="Owners">
/// What keeps the live objects alive; null when owners were not measured, or could not be and the census's note says why.
/// </param>
public sealed record LiveHeap(IReadOnlyDictionary<string, TypeTotal> Types, long Objects, long Bytes, int UnscannedStacks, OwnerCensus? Owners = null);

/// <summary>The live objects of one type in one dump.</summary>
/// <param name="Count">Number of live objects.</param>
/// <param name="Bytes">Bytes of the live objects.</param>
public readonly record struct TypeTotal(long Count, long Bytes);

/// <summary>Every owner of one dump: the roots and chains of types that keep its live objects alive.</summary>
/// <param name="SignatureVersion">How the signatures were computed; owners of two censuses compare only when it is the same.</param>
/// <param name="Items">Every owner, by signature.</param>
public sealed record OwnerCensus(string SignatureVersion, IReadOnlyDictionary<string, OwnerTotal> Items)
{
    internal static OwnerCensus Of(RetainedOwners owners)
    {
        // Every owner is listed, each with a parent that is listed too, so the deepest go first to add up what each
        // owner keeps alive.
        Dictionary<string, long> retainedCounts = new(owners.Items.Count, StringComparer.Ordinal);
        foreach (RetainedOwner owner in owners.Items.OrderByDescending(o => o.Steps.Count))
        {
            long count = CollectionsMarshal.GetValueRefOrAddDefault(retainedCounts, owner.Signature, out _) += owner.ObjectCount;
            if (owner.Parent is { } parent)
            {
                CollectionsMarshal.GetValueRefOrAddDefault(retainedCounts, parent, out _) += count;
            }
        }

        return new(owners.SignatureVersion, owners.Items.ToDictionary(
            o => o.Signature,
            o => new OwnerTotal(o.Parent, o.Root, o.Steps[^1], o.RetainedBytes, retainedCounts[o.Signature]),
            StringComparer.Ordinal));
    }
}

/// <summary>One owner of one dump and what it keeps alive.</summary>
/// <param name="Parent">The signature of the owner one step up; null for an owner a root holds directly.</param>
/// <param name="Root">The root the owner's chain starts from.</param>
/// <param name="Step">The last step of the owner's chain; the steps before it are those of its parent.</param>
/// <param name="RetainedBytes">Bytes the owner keeps alive: its own objects and those of the owners below it.</param>
/// <param name="RetainedCount">Objects the owner keeps alive: its own and those of the owners below it.</param>
public sealed record OwnerTotal(string? Parent, OwnerRoot Root, OwnerStep Step, long RetainedBytes, long RetainedCount);
