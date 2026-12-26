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
    public static RetainedReport Measure(DumpSession session, RetainedOptions options, CancellationToken cancellationToken = default) =>
        Measure(session, options, counted: null, cancellationToken);

    /// <summary>
    /// As <see cref="Measure(DumpSession, RetainedOptions, CancellationToken)"/>, and when <paramref name="counted"/> is
    /// set, the walk counts the live objects by type too and hands them to it.
    /// </summary>
    internal static RetainedReport Measure(DumpSession session, RetainedOptions options, Action<LiveCount>? counted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        Validate(options);
        long start = Stopwatch.GetTimestamp();
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        OutcomeReason? shortfall = Shortfall(session);
        if (shortfall is not null || session.Runtime is null)
        {
            return Report(dump, options, shortfall, measured: null, new RetainedTiming(Elapsed(start), null, null));
        }

        var heap = new HeapGraph(session.Runtime, cancellationToken, takeCensus: counted is not null, session: session);
        counted?.Invoke(LiveCount.Of(dump, heap, start));
        return Measure(dump, heap, options, start, cancellationToken);
    }

    /// <summary>The retained report of a heap whose marking is complete; the time since <paramref name="start"/> counts as graph time.</summary>
    internal static RetainedReport Measure(DumpSummary dump, HeapGraph heap, RetainedOptions options, long start, CancellationToken cancellationToken)
    {
        Validate(options);
        ReferenceGraph graph = ReferenceGraph.Build(heap, cancellationToken);
        double graphMs = Elapsed(start);
        using HeapDominators dominators = HeapDominators.Compute(graph, cancellationToken);
        HeapOwners owners = HeapOwners.Compute(dominators, cancellationToken);
        Measured measured = List(dominators, owners, heap, options, cancellationToken);
        double totalMs = Elapsed(start);
        return Report(dump, options, heap.Shortfall, measured, new RetainedTiming(totalMs, graphMs, totalMs - graphMs));
    }

    /// <summary>
    /// The retained report of dominators computed earlier: their graph in <paramref name="graphMs"/>, which counts as
    /// graph time, and the dominators in <paramref name="dominatorsMs"/>; <paramref name="dominators"/> stay usable.
    /// </summary>
    internal static RetainedReport Measure(DumpSummary dump, HeapDominators dominators, double graphMs, double dominatorsMs, RetainedOptions options, CancellationToken cancellationToken)
    {
        Validate(options);
        long start = Stopwatch.GetTimestamp();
        HeapOwners owners = HeapOwners.Compute(dominators, cancellationToken);
        Measured measured = List(dominators, owners, dominators.Graph.Heap, options, cancellationToken);
        double ownersMs = dominatorsMs + Elapsed(start);
        return Report(dump, options, dominators.Graph.Heap.Shortfall, measured, new RetainedTiming(graphMs + ownersMs, graphMs, ownersMs));
    }

    /// <summary>
    /// The report that measuring with <paramref name="options"/> gives, except for its timing, which is that of
    /// <paramref name="report"/>: listed from <paramref name="report"/>, which was measured with no limit on the items
    /// and a minimum of at most that of <paramref name="options"/>. The items are sorted largest first, so those that
    /// retain the minimum come first.
    /// </summary>
    internal static RetainedReport Narrow(RetainedReport report, RetainedOptions options)
    {
        Validate(options);
        if (report.Thresholds is not { Top: 0, MinBytes: var measuredMin } || measuredMin > options.MinBytes || report.Roots is { Skip: > 0 } || report.Owners is { Skip: > 0 })
        {
            throw new ArgumentException("The report lists fewer items than the options ask for.", nameof(report));
        }

        return report with
        {
            Thresholds = new RetainedThresholds(options.Top, options.MinBytes),
            Roots = report.Roots is { } roots ? NarrowRoots(roots, options) : null,
            Owners = report.Owners is { } owners ? NarrowOwners(owners, options) : null,
        };

        static RetainedRoots NarrowRoots(RetainedRoots roots, RetainedOptions options)
        {
            ListPage page = PageOf(roots.Items, r => r.RetainedBytes, options);
            return roots with { Total = page.Total, Skip = page.Skip, Truncated = page.Truncated, Items = [.. roots.Items.Skip(page.Skip).Take(page.Count)] };
        }

        static RetainedOwners NarrowOwners(RetainedOwners owners, RetainedOptions options)
        {
            ListPage page = PageOf(owners.Items, o => o.RetainedBytes, options);
            return owners with { Total = page.Total, Skip = page.Skip, Truncated = page.Truncated, Items = [.. owners.Items.Skip(page.Skip).Take(page.Count)] };
        }
    }

    // Where the page the options ask for is among the items, largest first, that retain at least the minimum.
    private static ListPage PageOf<T>(IReadOnlyList<T> items, Func<T, long> bytes, RetainedOptions options)
    {
        int total = 0;
        while (total < items.Count && bytes(items[total]) >= options.MinBytes)
        {
            total++;
        }

        return ListPage.Of(total, options.Skip, options.Top);
    }

    private static Measured List(HeapDominators dominators, HeapOwners owners, HeapGraph heap, RetainedOptions options, CancellationToken cancellationToken)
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
            new RetainedHeap(graph.Heap.LiveObjects, dominators.LiveBytes, graph.Roots.Count, dominators.LiveBytes - rootBytes),
            RootPage(roots, options),
            ListOwners(owners, heap, options, cancellationToken));
    }

    private static RetainedRoots RootPage(List<RetainedRoot> roots, RetainedOptions options)
    {
        (List<RetainedRoot> items, ListPage page) = ListPage.Take(roots, options.Skip, options.Top);
        return new RetainedRoots(page.Total, page.Skip, page.Truncated, items);
    }

    /// <summary>
    /// The owners that retain at least the minimum, largest first, then by signature: at most <see cref="RetainedOptions.Top"/>
    /// of them after the first <see cref="RetainedOptions.Skip"/>.
    /// </summary>
    internal static RetainedOwners ListOwners(HeapOwners owners, HeapGraph heap, RetainedOptions options, CancellationToken cancellationToken)
    {
        var signatures = new string?[owners.Owners.Count];
        var steps = new OwnerStep?[owners.Owners.Count];
        string SignatureOf(HeapOwner owner) => signatures[owner.Number] ??= owners.Signature(owner);
        OwnerStep StepOf(HeapOwner owner) => steps[owner.Number] ??= new OwnerStep(owners.TypeName(owner), owners.Field(owner, heap));

        List<HeapOwner> listed = [.. owners.Owners
            .Where(o => o.RetainedBytes >= options.MinBytes)
            .OrderByDescending(o => o.RetainedBytes)
            .ThenBy(SignatureOf, StringComparer.Ordinal)];
        ListPage page = ListPage.Of(listed.Count, options.Skip, options.Top);

        // A small minimum can list millions of owners, each with its chain: let the caller stop it.
        var items = new List<RetainedOwner>(page.Count);
        foreach (HeapOwner owner in listed.Skip(page.Skip).Take(page.Count))
        {
            if ((items.Count & 0xFFFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            (RootKind kind, string? name) = owners.Root(owner);
            items.Add(new RetainedOwner(
                SignatureOf(owner),
                owner.Parent >= 0 ? SignatureOf(owners.Owners[owner.Parent]) : null,
                new OwnerRoot(kind, name),
                [.. owners.Chain(owner).Select(StepOf)],
                owner.RetainedBytes,
                owner.ShallowBytes,
                owner.ObjectCount));
        }

        return new RetainedOwners(OwnerSignature.Version, page.Total, page.Skip, page.Truncated, items);
    }

    private static RetainedReport Report(DumpSummary dump, RetainedOptions options, OutcomeReason? shortfall, Measured? measured, RetainedTiming timing) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Dump = dump,
        Status = StatusOf(dump, shortfall),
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

    /// <summary>
    /// As <see cref="StatusOf(DumpSummary, bool)"/>, by why a report of the heap lacks something: partial too when a damaged dump
    /// lost part of what was measured.
    /// </summary>
    internal static AnalysisStatus StatusOf(DumpSummary dump, OutcomeReason? shortfall) =>
        shortfall == OutcomeReason.DumpDamaged ? AnalysisStatus.Partial : StatusOf(dump, IsMeasured(shortfall));

    /// <summary>Whether a report of the heap that gives this reason has numbers, although a damaged dump makes them too low.</summary>
    internal static bool IsMeasured(OutcomeReason? shortfall) => shortfall is null or OutcomeReason.DumpDamaged;

    /// <summary>Why the heap of the session cannot be measured; null when it can.</summary>
    internal static OutcomeReason? Shortfall(DumpSession session) =>
        session.Runtime is null ? OutcomeReason.NoRuntime : HeapState.Of(session.Summary).Shortfall(HeapAccess.Objects);

    internal static void Validate(RetainedOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MinBytes);
    }

    internal static double Elapsed(long start) => Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 3);

    private sealed record Measured(RetainedHeap Heap, RetainedRoots Roots, RetainedOwners Owners);
}
