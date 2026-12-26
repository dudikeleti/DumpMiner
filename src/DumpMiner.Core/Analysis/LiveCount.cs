// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Diff;
using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>The live objects of a heap by type, as one walk counted them, without owners.</summary>
/// <param name="dump">What the dump contains, as the walk started.</param>
/// <param name="heap">The live objects.</param>
/// <param name="graph">The graph whose walk counted them.</param>
/// <param name="totalMs">Milliseconds the walk took.</param>
internal sealed class LiveCount(DumpSummary dump, LiveHeap heap, HeapGraph graph, double totalMs)
{
    /// <summary>What the dump contains, as the walk started.</summary>
    public DumpSummary Dump => dump;

    /// <summary>The live objects.</summary>
    public LiveHeap Heap => heap;

    /// <summary>Milliseconds the walk took.</summary>
    public double TotalMs => totalMs;

    /// <summary>What a damaged dump lost of the heap, so the count is too low; null when nothing. The first use walks the heap.</summary>
    public HeapDamage? Damage => graph.Damage;

    /// <summary>Why the count is too low; null when it is not.</summary>
    public OutcomeReason? Shortfall => graph.Shortfall;

    /// <summary>The live heap, as the type report and the list of a type's objects give it.</summary>
    public LiveHeapTotals Totals => new(Heap.Objects, Heap.Bytes, Heap.Types.Count, Heap.UnscannedStacks);

    /// <summary>What a walk that took a census counted, <paramref name="start"/> being when it started.</summary>
    public static LiveCount Of(DumpSummary dump, HeapGraph graph, long start) =>
        new(dump, new LiveHeap(graph.CensusByName(), graph.LiveObjects, graph.LiveBytes, graph.UnscannedStacks), graph, RetainedAnalysis.Elapsed(start));
}
