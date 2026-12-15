// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Diff;
using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>
/// The measurements of one open dump's heap for a host that answers many requests on it, sharing walks of the heap
/// where the results are the same: every walk here counts the live objects by type, and the first count serves the type
/// report and the census without owners; the retained measurement serves every retained report with a minimum at least
/// its own and, measured with no minimum, the owners of a census. Once an object's retained size is asked for, the
/// heap's dominator tree is kept until disposal, for the objects and retained reports that follow. Not thread-safe: a
/// host serves one request at a time.
/// </summary>
/// <param name="session">The open dump; the measurements hold for as long as it stays open.</param>
internal sealed class HeapMeasurements(DumpSession session) : IDisposable
{
    private LiveCount? _live;
    private TypeCensus? _types;
    private ObjectList? _objects;
    private StringCensus? _strings;
    private RetainedReport? _retained;
    private HeapCensus? _census;
    private HeapCensus? _ownedCensus;
    private (HeapDominators Tree, double GraphMs)? _dominators;

    /// <summary>Number of completed walks of the heap; for tests.</summary>
    public int Walks { get; private set; }

    /// <summary>
    /// The type report with <paramref name="options"/>. The census of the live objects from the roots serves every page
    /// and filter of them; the first report of dead objects, of a part of the heap or by method table also walks every
    /// segment, and that census then serves every report.
    /// </summary>
    public TypeReport Types(TypeOptions options, CancellationToken cancellationToken)
    {
        if (_types?.Serves(options) != true)
        {
            _types = options.NeedsWalk ? TypeCensus.Take(session, walkSegments: true, Counted, cancellationToken)
                : _live is { } live ? TypeCensus.Of(live)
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
    /// The retained report with <paramref name="options"/>. A page with a larger minimum lists from the measurement of a
    /// smaller one, so paging measures the heap once; that measurement keeps every owner of its minimum until the dump
    /// closes.
    /// </summary>
    public RetainedReport Retained(RetainedOptions options, CancellationToken cancellationToken)
    {
        if (_retained is not { } measured || measured.Thresholds.MinBytes > options.MinBytes)
        {
            var all = new RetainedOptions { Top = 0, MinBytes = options.MinBytes };
            _retained = measured = _dominators is var (tree, graphMs)
                ? RetainedAnalysis.Measure(Summary(), tree, graphMs, all, cancellationToken)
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
            return _ownedCensus ??= _live is { } live && _retained is { Thresholds: { Top: 0, MinBytes: 0 }, Owners: { } all } measured
                ? HeapCensus.Of(session, live, OwnerCensus.Of(all), ownersMissing: null, (long)measured.Timing.TotalMs)
                : HeapCensus.Take(session, owners: true, Counted, Keep, cancellationToken);
        }

        // A census with owners that could not count the heap says why, and counting again would fail again.
        return _census ??= _live is { } counted ? HeapCensus.Of(session, counted, owners: null, ownersMissing: null, (long)counted.TotalMs)
            : _ownedCensus is { Heap: null } notCounted ? notCounted
            : HeapCensus.Take(session, owners: false, Counted, measured: null, cancellationToken);
    }

    /// <summary>
    /// The heap's dominator tree, computed on the first call and kept until disposal. The caller must not dispose it.
    /// The heap must be measurable (<see cref="RetainedAnalysis.Shortfall"/> is null).
    /// </summary>
    public HeapDominators Dominators(CancellationToken cancellationToken)
    {
        if (_dominators is not var (tree, _))
        {
            long start = Stopwatch.GetTimestamp();
            var heap = new HeapGraph(session.Runtime!, cancellationToken, takeCensus: true);
            Counted(LiveCount.Of(Summary(), heap, start));
            tree = HeapDominators.Compute(heap, cancellationToken);
            _dominators = (tree, RetainedAnalysis.Elapsed(start));
        }

        return tree;
    }

    /// <summary>Releases the memory-mapped arrays of the dominator tree and of the last object list.</summary>
    public void Dispose()
    {
        _objects?.Dispose();
        _objects = null;
        if (_dominators is var (tree, _))
        {
            tree.Dispose();
            _dominators = null;
        }
    }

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

    private void Counted(LiveCount live)
    {
        Walks++;
        _live ??= live;
    }
}
