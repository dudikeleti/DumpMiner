// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// Who keeps each live object alive: the dominators of a <see cref="ReferenceGraph"/> and each node's retained size,
/// the bytes that would be freed if nothing else referenced it. The retained size of a root node is what that root
/// alone keeps alive; objects that several roots reach are dominated by the virtual root. Dispose it to release the
/// memory-mapped arrays of the graph and of its dominators.
/// </summary>
internal sealed class HeapDominators : IDisposable
{
    private readonly ReferenceGraph?[] _owned;

    private HeapDominators(ReferenceGraph graph, RetainedIndex index, ReferenceGraph?[] owned)
    {
        Graph = graph;
        Index = index;
        _owned = owned;
    }

    /// <summary>The graph, without the roots that may be left on a stack (<see cref="HeapRoot.MayBeLeft"/>).</summary>
    public ReferenceGraph Graph { get; }

    public RetainedIndex Index { get; }

    /// <summary>Bytes of the live objects: the retained size of the virtual root.</summary>
    public long LiveBytes => Index.TotalBytes;

    /// <summary>The bytes a node keeps alive by itself, its own size included; 0 for a node no root reaches.</summary>
    public long Retained(int node) => Index.Retained(node);

    /// <summary>
    /// What the object at <paramref name="address"/> keeps alive by itself, and what keeps it alive; an object no root
    /// reaches retains nothing.
    /// </summary>
    public ObjectRetained Object(ulong address)
    {
        int node = Graph.NodeOf(address);
        if (node < 0)
        {
            return new ObjectRetained(Live: false, Bytes: 0, Objects: 0, Dominator: null, Root: null);
        }

        long objects = 0;
        Index.VisitDominated(node, _ => objects++);
        int dominator = Index.Dominator(node);
        ObjectRef? holder = Graph.IsObject(dominator)
            ? new ObjectRef { Address = Hex.Address(Graph.Address(dominator)), Type = Graph.Type(dominator)?.DisplayName ?? HeapGraph.UnknownType }
            : null;
        OwnerRoot? root = dominator == ReferenceGraph.VirtualRoot ? new OwnerRoot(RootKind.Multiple, null)
            : Graph.Root(dominator) is { } single ? new OwnerRoot(single.Kind, single.Name)
            : null;
        return new ObjectRetained(Live: true, Retained(node), objects, holder, root);
    }

    public static HeapDominators Compute(HeapGraph heap, CancellationToken cancellationToken) =>
        Compute(ReferenceGraph.Build(heap, cancellationToken), cancellationToken);

    /// <summary>Computes the dominators of <paramref name="graph"/>, which the result owns, and disposes it on failure.</summary>
    public static HeapDominators Compute(ReferenceGraph graph, CancellationToken cancellationToken) => Compute(graph, owned: graph, cancellationToken);

    /// <summary>Computes the dominators of <paramref name="graph"/>, which stays the caller's to dispose, after the result.</summary>
    public static HeapDominators Over(ReferenceGraph graph, CancellationToken cancellationToken) => Compute(graph, owned: null, cancellationToken);

    public void Dispose()
    {
        Index.Dispose();
        Array.ForEach(_owned, static g => g?.Dispose());
    }

    private static HeapDominators Compute(ReferenceGraph graph, ReferenceGraph? owned, CancellationToken cancellationToken)
    {
        ReferenceGraph? certain = null;
        try
        {
            certain = graph.WithoutLeft(cancellationToken);
            ReferenceGraph measured = certain ?? graph;
            return new HeapDominators(measured, RetainedIndex.Compute(measured.Graph, measured.Size, cancellationToken), [certain, owned]);
        }
        catch
        {
            certain?.Dispose();
            owned?.Dispose();
            throw;
        }
    }
}
