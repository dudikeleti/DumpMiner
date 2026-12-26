// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Diff;
using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>
/// The measurements of one open dump's heap for a host that answers many requests on it, sharing walks of the heap
/// where the results are the same. The marked heap, its reference graph, their dominators and the index of who
/// references whom are built once, by the first request that needs them (an analysis included), and kept until
/// disposal: types, retained reports, objects' retained sizes, roots, referrers and what-ifs read them instead of
/// walking the heap again. Every walk here counts the live objects by type, and the first count serves the type report
/// and the census without owners; the retained measurement serves every retained report with a minimum at least its own
/// and, measured with no minimum, the owners of a census. Not thread-safe: a host serves one request at a time.
/// </summary>
/// <param name="session">The open dump; the measurements hold for as long as it stays open.</param>
internal sealed class HeapMeasurements(DumpSession session) : IDisposable
{
    private LiveCount? _live;
    private TypeCensus? _types;
    private ObjectList? _objects;
    private StringCensus? _strings;
    private HeapQueryRun? _query;
    private RetainedReport? _retained;
    private HeapCensus? _census;
    private HeapCensus? _ownedCensus;
    private (HeapGraph Heap, double Ms)? _marked;
    private (ReferenceGraph Graph, double Ms)? _references;
    private (HeapDominators Tree, double Ms)? _dominators;
    private RootIndex? _roots;

    /// <summary>Number of completed walks of the heap; for tests.</summary>
    public int Walks { get; private set; }

    /// <summary>
    /// The type report with <paramref name="options"/>. The census of the live objects from the roots, taken with the
    /// heap graph the other measurements share, serves every page and filter of them; the first report of dead objects,
    /// of a part of the heap or by method table also walks every segment, and that census then serves every report.
    /// </summary>
    public TypeReport Types(TypeOptions options, CancellationToken cancellationToken)
    {
        if (_types?.Serves(options) != true)
        {
            if (!options.NeedsWalk && _live is null && RetainedAnalysis.Shortfall(session) is null)
            {
                Heap(cancellationToken);
            }

            _types = options.NeedsWalk ? TypeCensus.Take(session, walkSegments: true, Counted, cancellationToken)
                : Live(cancellationToken) is { } live ? TypeCensus.Of(live)
                : TypeCensus.Take(session, walkSegments: false, Counted, cancellationToken);
        }

        return _types.Report(options);
    }

    /// <summary>
    /// The objects of one type, or of every type from a size on, with <paramref name="options"/>. A host pages through
    /// one list, so the last list serves every page; another type or size walks again.
    /// </summary>
    public ObjectListReport Objects(ObjectListOptions options, CancellationToken cancellationToken)
    {
        if (_objects?.Holds(options) != true)
        {
            // Let the last type's list go before the walk, which may take a while and allocate much; a cancelled walk
            // keeps none.
            _objects?.Dispose();
            _objects = null;
            _objects = ObjectList.Take(session, options, keep: null, Counted, cancellationToken);
        }

        return _objects.Report(options);
    }

    /// <summary>
    /// The string report with <paramref name="options"/>. The last count serves every page and filter of its liveness;
    /// another liveness counts again.
    /// </summary>
    public StringReport Strings(StringOptions options, CancellationToken cancellationToken)
    {
        if (_strings?.Liveness != options.Liveness)
        {
            _strings = null;
            _strings = StringCensus.Take(session, options.Liveness, Counted, cancellationToken);
        }

        return _strings.Report(options);
    }

    /// <summary>
    /// The answer to <paramref name="query"/>. The last query's objects or groups serve every page of its answer; another
    /// query looks at the objects of the marked heap again.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="options">The page.</param>
    /// <param name="onePage">Whether no other page will be asked for, so that only the objects up to its end are kept.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="ArgumentException">The query is not valid, or not one this dump can answer.</exception>
    public HeapQueryReport Query(HeapQuery query, HeapQueryOptions options, bool onePage, CancellationToken cancellationToken)
    {
        HeapQuery.Validate(query);
        HeapQueryOptions.Validate(options);
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return HeapQueryRun.NotMeasured(Summary(), query, shortfall, totalMs: 0);
        }

        if (_query?.Holds(query, options) != true)
        {
            _query?.Dispose();
            _query = null;
            HeapGraph heap = Heap(cancellationToken);
            int? keep = onePage && options.Top > 0 ? (int)Math.Min(Array.MaxLength, (long)options.Skip + options.Top) : null;
            _query = HeapQueryRun.Take(session, query, heap, _live!.Totals, () => Roots(cancellationToken).Holders(new FieldSignatures(session)), keep, cancellationToken);
        }

        return _query.Report(query, options, cancellationToken);
    }

    /// <summary>What a query can read of the objects of a type, from the marked heap.</summary>
    /// <exception cref="ArgumentException">The type has no name, or the path names no field of it.</exception>
    public FieldListReport Fields(FieldListOptions options, CancellationToken cancellationToken)
    {
        FieldListOptions.Validate(options);
        return RetainedAnalysis.Shortfall(session) is { } shortfall
            ? FieldListReport.NotMeasured(Summary(), options, shortfall)
            : FieldListReport.Of(session, Summary(), Heap(cancellationToken), options, cancellationToken);
    }

    /// <summary>
    /// The retained report with <paramref name="options"/>. A page with a larger minimum lists from the measurement of a
    /// smaller one, so paging measures the heap once; that measurement keeps every owner of its minimum until the dump
    /// closes.
    /// </summary>
    public RetainedReport Retained(RetainedOptions options, CancellationToken cancellationToken)
    {
        if (_retained is not { } measured || measured.Thresholds.MinBytes > options.MinBytes)
        {
            var all = new RetainedOptions { Top = 0, MinBytes = options.MinBytes };
            _retained = measured = RetainedAnalysis.Shortfall(session) is null
                ? RetainedAnalysis.Measure(Summary(), Dominators(cancellationToken), GraphMs, _dominators!.Value.Ms, all, cancellationToken)
                : RetainedAnalysis.Measure(session, all, Counted, cancellationToken);
        }

        return RetainedAnalysis.Narrow(measured, options);
    }

    /// <summary>
    /// The census that a diff compares, with owners when <paramref name="owners"/> is set. Each diff that includes this
    /// dump compares the same census.
    /// </summary>
    public HeapCensus Census(bool owners, CancellationToken cancellationToken)
    {
        if (owners)
        {
            if (_ownedCensus is { } kept)
            {
                return kept;
            }

            if (Live(cancellationToken) is { } live && _retained is { Thresholds: { Top: 0, MinBytes: 0 }, Owners: { } all } measured)
            {
                return _ownedCensus = HeapCensus.Of(session, live, OwnerCensus.Of(all), ownersMissing: null, (long)measured.Timing.TotalMs);
            }

            if (RetainedAnalysis.Shortfall(session) is null)
            {
                try
                {
                    HeapDominators tree = Dominators(cancellationToken);
                    RetainedReport every = RetainedAnalysis.Measure(Summary(), tree, GraphMs, _dominators!.Value.Ms, AllOwners, cancellationToken);
                    Keep(every);
                    return _ownedCensus = HeapCensus.Of(session, _live!, OwnerCensus.Of(every.Owners!), ownersMissing: null, (long)every.Timing.TotalMs);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The census's own walk says what could not be measured, as a census without this dump's owners.
                }
            }

            return _ownedCensus = HeapCensus.Take(session, owners: true, Counted, Keep, cancellationToken);
        }

        // A census with owners that could not count the heap says why, and counting again would fail again.
        return _census ??= Live(cancellationToken) is { } counted ? HeapCensus.Of(session, counted, owners: null, ownersMissing: null, (long)counted.TotalMs)
            : _ownedCensus is { Heap: null } notCounted ? notCounted
            : HeapCensus.Take(session, owners: false, Counted, measured: null, cancellationToken);
    }

    /// <summary>
    /// The heap marked from its roots, with the live objects counted by type: the first call walks the heap, and the
    /// graph is kept until disposal, checking <paramref name="cancellationToken"/> in the queries that follow. The heap
    /// must be measurable (<see cref="RetainedAnalysis.Shortfall"/> is null).
    /// </summary>
    public HeapGraph Heap(CancellationToken cancellationToken)
    {
        if (_marked is not var (heap, _))
        {
            long start = Stopwatch.GetTimestamp();
            heap = new HeapGraph(session.Runtime!, cancellationToken, takeCensus: true, session: session);
            Counted(LiveCount.Of(Summary(), heap, start));
            _marked = (heap, RetainedAnalysis.Elapsed(start));
        }

        heap.CancelQueriesWith(cancellationToken);
        return heap;
    }

    /// <summary>
    /// The heap's dominator tree, computed on the first call and kept until disposal. The caller must not dispose it.
    /// The heap must be measurable (<see cref="RetainedAnalysis.Shortfall"/> is null).
    /// </summary>
    public HeapDominators Dominators(CancellationToken cancellationToken)
    {
        if (_dominators is not var (tree, _))
        {
            ReferenceGraph graph = References(cancellationToken);
            long start = Stopwatch.GetTimestamp();
            tree = HeapDominators.Over(graph, cancellationToken);
            _dominators = (tree, RetainedAnalysis.Elapsed(start));
        }

        tree.Graph.Heap.CancelQueriesWith(cancellationToken);
        return tree;
    }

    /// <summary>
    /// The index of who references each live object, for roots and referrers, built on the first call and kept until
    /// disposal. The heap must be measurable (<see cref="RetainedAnalysis.Shortfall"/> is null).
    /// </summary>
    public RootIndex Roots(CancellationToken cancellationToken)
    {
        ReferenceGraph graph = References(cancellationToken);
        return _roots ??= RootIndex.Build(session, graph, cancellationToken);
    }

    /// <summary>The what-if report of <paramref name="cuts"/>, cut from the kept dominators. The heap must be measurable.</summary>
    /// <exception cref="UnmatchedCutException">A cut matches no reference.</exception>
    public WhatIfReport WhatIf(IReadOnlyList<HeapCut> cuts, RetainedOptions options, CancellationToken cancellationToken)
    {
        WhatIfAnalysis.Validate(cuts, options);
        HeapDominators before = Dominators(cancellationToken);
        return WhatIfAnalysis.Measure(Summary(), before, GraphMs + _dominators!.Value.Ms, cuts, options, cancellationToken);
    }

    /// <summary>Releases the memory-mapped arrays of the graphs, the dominator tree, the index, the last object list and the last query.</summary>
    public void Dispose()
    {
        _objects?.Dispose();
        _objects = null;
        _query?.Dispose();
        _query = null;
        _roots?.Dispose();
        _roots = null;
        if (_dominators is var (tree, _))
        {
            tree.Dispose();
            _dominators = null;
        }

        if (_references is var (graph, _))
        {
            graph.Dispose();
            _references = null;
        }

        _marked = null;
    }

    // Time spent marking the heap and building its reference graph.
    private double GraphMs => (_marked?.Ms ?? 0) + (_references?.Ms ?? 0);

    private ReferenceGraph References(CancellationToken cancellationToken)
    {
        HeapGraph heap = Heap(cancellationToken);
        if (_references is not var (graph, _))
        {
            long start = Stopwatch.GetTimestamp();
            graph = ReferenceGraph.Build(heap, cancellationToken);
            _references = (graph, RetainedAnalysis.Elapsed(start));
        }

        return graph;
    }

    private static readonly RetainedOptions AllOwners = new() { Top = 0, MinBytes = 0 };

    private DumpSummary Summary() => session.Summary with { SymbolNotes = session.SymbolNotes };

    // A census measures every owner and root, more than a retained report usually lists: keep what one with the default
    // minimum lists, so that the retained reports that follow measure nothing.
    private void Keep(RetainedReport all)
    {
        if (_retained is null || _retained.Thresholds.MinBytes > RetainedOptions.DefaultMinBytes)
        {
            _retained = RetainedAnalysis.Narrow(all, new RetainedOptions { Top = 0, MinBytes = RetainedOptions.DefaultMinBytes });
        }
    }

    // The live objects counted so far, checking the request's own token when they look for what the dump lost.
    private LiveCount? Live(CancellationToken cancellationToken)
    {
        _marked?.Heap.CancelQueriesWith(cancellationToken);
        return _live;
    }

    private void Counted(LiveCount live)
    {
        Walks++;
        _live ??= live;
    }
}
