// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Diff;
using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>The live objects of a heap by type, as one walk counted them, without owners.</summary>
/// <param name="Dump">What the dump contains, as the walk started.</param>
/// <param name="Heap">The live objects.</param>
/// <param name="TotalMs">Milliseconds the walk took.</param>
internal sealed record LiveCount(DumpSummary Dump, LiveHeap Heap, double TotalMs)
{
    /// <summary>The live heap, as the type report and the list of a type's objects give it.</summary>
    public LiveHeapTotals Totals => new(Heap.Objects, Heap.Bytes, Heap.Types.Count, Heap.UnscannedStacks);

    /// <summary>What a walk that took a census counted, <paramref name="start"/> being when it started.</summary>
    public static LiveCount Of(DumpSummary dump, HeapGraph graph, long start) =>
        new(dump, new LiveHeap(graph.CensusByName(), graph.LiveObjects, graph.LiveBytes, graph.UnscannedThreads.Count), RetainedAnalysis.Elapsed(start));
}
