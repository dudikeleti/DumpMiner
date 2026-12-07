// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>Measures what keeps a dump's live objects alive: one call per dump, for the command line, agents and dump comparison.</summary>
public static class RetainedAnalysis
{
    /// <summary>The hint for a temporary folder without room for a reference graph.</summary>
    public const string TemporarySpaceHint = "Free space in the temporary folder, or point TMPDIR (TEMP on Windows) to a larger disk.";

    /// <summary>
    /// The retained sizes of the roots and owners of the first runtime in <paramref name="session"/> that opened. A dump
    /// whose heap a walk cannot see whole gives a partial report without a heap.
    /// </summary>
    public static RetainedReport Measure(DumpSession session, RetainedOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        Validate(options);
        long start = Stopwatch.GetTimestamp();
        OutcomeReason? shortfall = Shortfall(session);
        if (shortfall is not null || session.Runtime is null)
        {
            return Report(session.Summary with { SymbolNotes = session.SymbolNotes }, options, shortfall, measured: null, new RetainedTiming(Elapsed(start), null, null));
        }

        var heap = new HeapGraph(session.Runtime, cancellationToken);
        return Measure(session.Summary with { SymbolNotes = session.SymbolNotes }, heap, options, start, cancellationToken);
    }

    /// <summary>The retained report of a heap whose marking is complete; the time since <paramref name="start"/> counts as graph time.</summary>
    internal static RetainedReport Measure(DumpSummary dump, HeapGraph heap, RetainedOptions options, long start, CancellationToken cancellationToken)
    {
        Validate(options);
        ReferenceGraph graph = ReferenceGraph.Build(heap, cancellationToken);
        double graphMs = Elapsed(start);
        using HeapDominators dominators = HeapDominators.Compute(graph, cancellationToken);
        HeapOwners owners = HeapOwners.Compute(dominators, cancellationToken);
        Measured measured = List(dominators, owners, heap, options);
        double totalMs = Elapsed(start);
        return Report(dump, options, shortfall: null, measured, new RetainedTiming(totalMs, graphMs, totalMs - graphMs));
    }

    private static Measured List(HeapDominators dominators, HeapOwners owners, HeapGraph heap, RetainedOptions options)
    {
        ReferenceGraph graph = dominators.Graph;
        List<RetainedRoot> roots = [];
        long rootBytes = 0;
        for (int node = ReferenceGraph.VirtualRoot + 1; node < graph.FirstObject; node++)
        {
            long retained = dominators.Retained(node);
            rootBytes += retained;
            if (retained >= options.MinBytes)
            {
                GraphRoot root = graph.Root(node)!;
                roots.Add(new RetainedRoot(root.Kind, root.Name, retained));
            }
        }

        roots.Sort(static (a, b) => b.RetainedBytes.CompareTo(a.RetainedBytes) is not 0 and var bytes ? bytes
            : a.Kind.CompareTo(b.Kind) is not 0 and var kind ? kind
            : string.CompareOrdinal(a.Name, b.Name));

        return new Measured(
            new RetainedHeap(graph.ObjectCount, dominators.LiveBytes, graph.Roots.Count, dominators.LiveBytes - rootBytes),
            new RetainedRoots(roots.Count, options.Top > 0 && roots.Count > options.Top, options.Top > 0 ? roots[..Math.Min(options.Top, roots.Count)] : roots),
            ListOwners(owners, heap, options));
    }

    /// <summary>The owners that retain at least the minimum, largest first, then by signature, at most <see cref="RetainedOptions.Top"/>.</summary>
    internal static RetainedOwners ListOwners(HeapOwners owners, HeapGraph heap, RetainedOptions options)
    {
        var signatures = new string?[owners.Owners.Count];
        var steps = new OwnerStep?[owners.Owners.Count];
        string SignatureOf(HeapOwner owner) => signatures[owner.Number] ??= owners.Signature(owner);
        OwnerStep StepOf(HeapOwner owner) => steps[owner.Number] ??= new OwnerStep(owners.TypeName(owner), owners.Field(owner, heap));

        List<HeapOwner> listed = [.. owners.Owners
            .Where(o => o.RetainedBytes >= options.MinBytes)
            .OrderByDescending(o => o.RetainedBytes)
            .ThenBy(SignatureOf, StringComparer.Ordinal)];
        int total = listed.Count;
        if (options.Top > 0 && listed.Count > options.Top)
        {
            listed.RemoveRange(options.Top, listed.Count - options.Top);
        }

        List<RetainedOwner> items = [.. listed.Select(owner =>
        {
            (RootKind kind, string? name) = owners.Root(owner);
            return new RetainedOwner(
                SignatureOf(owner),
                owner.Parent >= 0 ? SignatureOf(owners.Owners[owner.Parent]) : null,
                new OwnerRoot(kind, name),
                [.. owners.Chain(owner).Select(StepOf)],
                owner.RetainedBytes,
                owner.ShallowBytes,
                owner.ObjectCount);
        })];

        return new RetainedOwners(OwnerSignature.Version, total, items.Count < total, items);
    }

    private static RetainedReport Report(DumpSummary dump, RetainedOptions options, OutcomeReason? shortfall, Measured? measured, RetainedTiming timing) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Dump = dump,
        Status = StatusOf(dump, measured is not null),
        ReasonCode = shortfall,
        Thresholds = new RetainedThresholds(options.Top, options.MinBytes),
        Heap = measured?.Heap,
        Roots = measured?.Roots,
        Owners = measured?.Owners,
        Timing = timing,
    };

    /// <summary>Failed when nothing was measured, partial when a runtime could not be opened, complete otherwise.</summary>
    internal static AnalysisStatus StatusOf(DumpSummary dump, bool measured) =>
        !measured ? AnalysisStatus.Failed
        : dump.Runtimes.All(r => r.Error is null) ? AnalysisStatus.Complete
        : AnalysisStatus.Partial;

    /// <summary>Why the heap of the session cannot be measured; null when it can.</summary>
    internal static OutcomeReason? Shortfall(DumpSession session) =>
        session.Runtime is null ? OutcomeReason.NoRuntime : HeapState.Of(session.Summary).Shortfall(HeapAccess.Objects);

    internal static void Validate(RetainedOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MinBytes);
    }

    internal static double Elapsed(long start) => Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 3);

    private sealed record Measured(RetainedHeap Heap, RetainedRoots Roots, RetainedOwners Owners);
}
