// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// Who keeps each live object alive: the dominators of a <see cref="ReferenceGraph"/> and each node's retained size,
/// the bytes that would be freed if nothing else referenced it. The retained size of a root node is what that root
/// alone keeps alive; objects that several roots reach are dominated by the virtual root. Dispose it to release the
/// graph's memory-mapped arrays.
/// </summary>
internal sealed class HeapDominators : IDisposable
{
    private HeapDominators(ReferenceGraph graph, RetainedIndex index)
    {
        Graph = graph;
        Index = index;
    }

    public ReferenceGraph Graph { get; }

    public RetainedIndex Index { get; }

    /// <summary>Bytes of the live objects: the retained size of the virtual root.</summary>
    public long LiveBytes => Index.TotalBytes;

    /// <summary>The bytes a node keeps alive by itself, its own size included; 0 for a node no root reaches.</summary>
    public long Retained(int node) => Index.Retained(node);

    public static HeapDominators Compute(HeapGraph heap, CancellationToken cancellationToken) =>
        Compute(ReferenceGraph.Build(heap, cancellationToken), cancellationToken);

    /// <summary>Computes the dominators of <paramref name="graph"/>, which the result owns, and disposes it on failure.</summary>
    public static HeapDominators Compute(ReferenceGraph graph, CancellationToken cancellationToken)
    {
        try
        {
            return new HeapDominators(graph, RetainedIndex.Compute(graph.Graph, graph.Size, cancellationToken));
        }
        catch
        {
            graph.Dispose();
            throw;
        }
    }

    public void Dispose() => Graph.Dispose();
}
