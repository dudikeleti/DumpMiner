// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using DumpMiner.Analysis;

namespace DumpMiner.Rules;

/// <summary>A reference to an object: the field that holds it, and the object or root whose field it is.</summary>
/// <param name="Field">The field, as <c>Namespace.Type.Field</c>, or the static field when a root holds the object.</param>
/// <param name="Referrer">The object whose field it is; 0 when a static or thread-static field holds the object.</param>
internal readonly record struct HeapHolder(string Field, ulong Referrer);

/// <summary>
/// Who references chosen objects of the live heap, and a chain of references from a root to them, found over the heap's
/// references turned around. Turning them around reads every reference once, so a rule builds this only for objects it
/// reports. Dispose it to release the reversed graph.
/// </summary>
internal sealed class HeapHolders : IDisposable
{
    // Objects a search for a root visits at most, so that a search on a huge heap ends.
    private const int MaxVisited = 2_000_000;

    private readonly HeapGraph _heap;
    private readonly ReferenceGraph _graph;
    private readonly CompressedGraph _referrers;

    public HeapHolders(HeapGraph heap, HeapDominators dominators, CancellationToken cancellationToken)
    {
        _heap = heap;
        _graph = dominators.Graph;
        _referrers = _graph.Graph.Reverse(cancellationToken);
    }

    /// <summary>
    /// The fields that reference the object at <paramref name="address"/>: a field of the program's own types first, then
    /// a static or thread-static field, then any other, each group in name order. Array elements are not fields.
    /// </summary>
    public IReadOnlyList<HeapHolder> Of(ulong address)
    {
        int node = _graph.NodeOf(address);
        if (node < 0)
        {
            return [];
        }

        List<HeapHolder> holders = [];
        foreach (int referrer in _referrers.Successors(node))
        {
            if (_graph.Root(referrer) is { Kind: RootKind.StaticField or RootKind.ThreadStatic } root)
            {
                holders.Add(new HeapHolder(root.Name, 0));
            }
            else if (_graph.IsObject(referrer) && _graph.Address(referrer) is var from && _heap.FieldId(from, address) is { } field)
            {
                holders.Add(new HeapHolder(field, from));
            }
        }

        return [.. holders
            .Distinct()
            .OrderBy(static h => ClrTasks.IsProgramMethod(h.Field) ? 0 : h.Referrer == 0 ? 1 : 2)
            .ThenBy(static h => h.Field, StringComparer.Ordinal)];
    }

    /// <summary>An array that references the object at <paramref name="address"/>, the first by address; null when none does.</summary>
    public ulong? ArrayWith(ulong address)
    {
        int first = 0;
        foreach (int referrer in _graph.NodeOf(address) is >= 0 and var node ? _referrers.Successors(node) : [])
        {
            if (_graph.Type(referrer)?.IsArray == true && (first == 0 || referrer < first))
            {
                first = referrer;
            }
        }

        return first == 0 ? null : _graph.Address(first);
    }

    /// <summary>
    /// A shortest chain of references from a root to the object at <paramref name="address"/>, through the object at
    /// <paramref name="through"/> when it is not 0, which must reference it. A static field, a thread-static field or a
    /// handle is preferred over a thread's stack, whose references can be stale; null when no root is found within the
    /// search limit.
    /// </summary>
    public ObjectPathEvidence? PathTo(ulong address, ulong through, string title) =>
        ChainTo(through == 0 ? address : through) is { } chain
            ? _heap.DescribePath(chain.Root, through == 0 ? chain.Path : [.. chain.Path, address], title)
            : null;

    /// <summary>
    /// A shortest chain of references from a root to the object at <paramref name="address"/>, chosen as <see cref="PathTo"/>
    /// chooses it, and not through an object of the type <paramref name="around"/> when another chain exists.
    /// </summary>
    public RootChain? ChainTo(ulong address, string? around = null)
    {
        int start = _graph.NodeOf(address);
        if (start < 0)
        {
            return null;
        }

        Dictionary<int, int> next = new() { [start] = -1 };
        Queue<int> queue = new([start]);
        (int Root, int Object)? stack = null;
        while (queue.Count > 0 && next.Count < MaxVisited)
        {
            int node = queue.Dequeue();
            foreach (int referrer in _referrers.Successors(node))
            {
                if (_graph.Root(referrer) is { } root)
                {
                    if (root.Kind != RootKind.Stack)
                    {
                        return Chain(root, node, next);
                    }

                    stack ??= (referrer, node);
                }
                else if (_graph.IsObject(referrer) && (around is null || _graph.Type(referrer)?.DisplayName != around) && next.TryAdd(referrer, node))
                {
                    queue.Enqueue(referrer);
                }
            }
        }

        return stack is { } found ? Chain(_graph.Root(found.Root)!, found.Object, next)
            : around is not null ? ChainTo(address)
            : null;
    }

    /// <summary>
    /// How the program keeps the object at <paramref name="address"/> longer than one method runs, and where; null when only
    /// the variables of running methods hold it.
    /// </summary>
    public (RootChain Chain, ProgramPlace? Place)? KeptPlace(ulong address) =>
        ChainTo(address) is { } chain && ProgramPlace.On(_heap, chain) is var place && (!chain.Root.IsPassing || place is { Subject.Kind: SubjectKind.Field })
            ? (chain, place)
            : null;

    /// <summary>
    /// The place of the program nearest to the object at <paramref name="address"/>, on any way that leads to it, for an
    /// object that <see cref="ChainTo"/> has no use for: one of a tree or list whose objects all reference each other, or one
    /// that a stale slot of a stack references too. Null when only libraries lead to it.
    /// </summary>
    public ProgramPlace? PlaceNear(ulong address, CancellationToken cancellationToken)
    {
        int start = _graph.NodeOf(address);
        if (start < 0)
        {
            return null;
        }

        bool[] isProgramType = [.. _graph.Types.Select(static t => t.DisplayName is { } name && ClrTasks.IsProgramMethod(ClrTasks.AsyncMethod(name) ?? name))];
        var seen = new BitArray(_graph.NodeCount) { [start] = true };
        Queue<int> queue = new([start]);
        while (queue.TryDequeue(out int node))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (int referrer in _referrers.Successors(node))
            {
                if (_graph.Root(referrer) is { Kind: RootKind.StaticField or RootKind.ThreadStatic } root && ProgramPlace.IsProgramField(root.Name))
                {
                    return new ProgramPlace(root.Name, Subject.Field(root.Name));
                }

                if (!_graph.IsObject(referrer) || seen[referrer])
                {
                    continue;
                }

                if (_graph.TypeNumber(referrer) is >= 0 and var type && isProgramType[type] && ProgramPlace.Of(_heap, _graph.Address(referrer), _graph.Address(node)) is { } place)
                {
                    return place;
                }

                seen[referrer] = true;
                queue.Enqueue(referrer);
            }
        }

        return null;
    }

    /// <summary>What references the object at <paramref name="address"/>: roots, with address 0, and live objects.</summary>
    public IEnumerable<(GraphRoot? Root, ulong Object)> ReferrersOf(ulong address)
    {
        int node = _graph.NodeOf(address);
        return node < 0 ? [] : Read(node);

        IEnumerable<(GraphRoot?, ulong)> Read(int target)
        {
            foreach (int referrer in _referrers.Successors(target).ToArray())
            {
                if (_graph.Root(referrer) is { } root)
                {
                    yield return (root, 0);
                }
                else if (_graph.IsObject(referrer))
                {
                    yield return (null, _graph.Address(referrer));
                }
            }
        }
    }

    public void Dispose() => _referrers.Dispose();

    // The chain from the root's object, following each node toward the start.
    private RootChain Chain(GraphRoot root, int first, Dictionary<int, int> next)
    {
        List<ulong> path = [];
        for (int node = first; node >= 0; node = next[node])
        {
            path.Add(_graph.Address(node));
        }

        return new RootChain(new HeapRoot(root.Kind, root.Name, root.Object), path);
    }
}

/// <summary>A chain of references from a root.</summary>
/// <param name="Root">The root.</param>
/// <param name="Path">The objects, from the one that the root references.</param>
internal sealed record RootChain(HeapRoot Root, IReadOnlyList<ulong> Path);
