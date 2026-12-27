// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The live heap of a <see cref="HeapGraph"/> as a graph of integer nodes. Node 0 is a virtual root with an edge to
/// every root; each root (a static field, a thread's value of a thread-static field, a GC handle, a thread's stack, the
/// finalization queue) is a node with an
/// edge to every object it references; then every live object, in address order, with an edge to every live object
/// it references. The edges are the ones the marking followed, so the graph reaches exactly the live objects. Its
/// arrays are memory-mapped when large (<see cref="LargeArray{T}"/>); dispose it to release them.
/// </summary>
internal sealed class ReferenceGraph : IDisposable
{
    /// <summary>The virtual root, from which every root has an edge.</summary>
    public const int VirtualRoot = 0;

    /// <summary>The type number of a node that is not an object, or whose type the dump does not describe.</summary>
    public const int NoType = -1;

    private const int CancellationInterval = 1 << 14;

    private readonly HeapGraph _heap;
    private readonly GraphRoot[] _roots;
    private readonly LargeArray<uint> _sizes;
    private readonly Dictionary<int, long> _largeSizes;
    private readonly LargeArray<int> _types;
    private readonly ClrType[] _typeList;
    private readonly bool _ownsNodes;

    private ReferenceGraph(HeapGraph heap, CompressedGraph graph, GraphRoot[] roots, LargeArray<uint> sizes, Dictionary<int, long> largeSizes, LargeArray<int> types, ClrType[] typeList, bool ownsNodes = true)
    {
        _ownsNodes = ownsNodes;
        _heap = heap;
        Graph = graph;
        _roots = roots;
        _sizes = sizes;
        _largeSizes = largeSizes;
        _types = types;
        _typeList = typeList;
    }

    public CompressedGraph Graph { get; }

    // The references of roots that may be left on a stack: the root's node, and the object's number among the objects.
    private HashSet<(int Root, int Object)> Left { get; init; } = [];

    public int NodeCount => Graph.NodeCount;

    /// <summary>The root nodes, in node order from node 1.</summary>
    public IReadOnlyList<GraphRoot> Roots => _roots;

    /// <summary>The node of the live object with the lowest address; the objects follow it in address order.</summary>
    public int FirstObject => _roots.Length + 1;

    public int ObjectCount => NodeCount - FirstObject;

    /// <summary>The distinct types of the live objects, indexed by <see cref="TypeNumber"/>.</summary>
    public IReadOnlyList<ClrType> Types => _typeList;

    public bool IsObject(int node) => node >= FirstObject;

    /// <summary>The root a root node stands for; null for any other node.</summary>
    public GraphRoot? Root(int node) => node is > VirtualRoot && node < FirstObject ? _roots[node - 1] : null;

    /// <summary>Size in bytes of an object node; 0 for the virtual root and the root nodes.</summary>
    public long Size(int node) => _sizes.Span[node] is var size && size == uint.MaxValue ? _largeSizes[node] : size;

    /// <summary>The number of an object node's type in <see cref="Types"/>; <see cref="NoType"/> for other nodes.</summary>
    public int TypeNumber(int node) => _types.Span[node];

    public ClrType? Type(int node) => _types.Span[node] is >= 0 and var number ? _typeList[number] : null;

    /// <summary>The heap the graph was built from.</summary>
    public HeapGraph Heap => _heap;

    /// <summary>The node of the live object at <paramref name="address"/>; -1 when no live object starts there.</summary>
    public int NodeOf(ulong address) => NodeOf(_heap.Marks, FirstObject, address);

    public ulong Address(int node) => IsObject(node) ? AddressOf(_heap.Marks, FirstObject, node) : 0;

    /// <summary>
    /// The node of the live object at <paramref name="address"/> in a graph of these marks whose objects start at
    /// <paramref name="firstObject"/>; -1 when no live object starts there.
    /// </summary>
    internal static int NodeOf(ObjectMarks marks, int firstObject, ulong address) =>
        marks.IndexOf(address) is >= 0 and var index && marks.AddressOf(index) == address ? firstObject + index : -1;

    /// <summary>The address of an object node in a graph of these marks whose objects start at <paramref name="firstObject"/>.</summary>
    internal static ulong AddressOf(ObjectMarks marks, int firstObject, int node) => marks.AddressOf(node - firstObject);

    /// <summary>Builds the graph from a heap whose marking is complete. Reads every live object's references once more.</summary>
    public static ReferenceGraph Build(HeapGraph heap, CancellationToken cancellationToken)
    {
        ObjectMarks marks = heap.Marks;
        marks.BuildIndex();

        // Each static field, thread-static value and GC handle is a root of its own; a thread's stack and the
        // finalization queue are one root each, however many objects they reference.
        Dictionary<(RootKind Kind, string Name, ulong Object), int> rootNodes = [];
        List<GraphRoot> roots = [];
        List<(int Root, int Object)> rootEdges = [];
        HashSet<(int Root, int Object)> left = [];
        HashSet<(int Root, int Object)> onStacks = [];
        foreach (HeapRoot root in heap.RootReferences)
        {
            // A stack word in a live object's slot that is not its start is not a reference to it.
            int index = marks.IndexOf(root.Object);
            if (index < 0 || marks.AddressOf(index) != root.Object)
            {
                continue;
            }

            var key = (root.Kind, root.Name, root.Kind is RootKind.Stack or RootKind.FinalizerQueue ? 0 : root.Object);
            if (!rootNodes.TryGetValue(key, out int rootNode))
            {
                rootNode = roots.Count + 1;
                rootNodes.Add(key, rootNode);
                roots.Add(new GraphRoot(root.Kind, root.Name, key.Item3));
            }

            rootEdges.Add((rootNode, index));
            if (root.Kind == RootKind.Stack)
            {
                (root.MayBeLeft ? left : onStacks).Add((rootNode, index));
            }
        }

        left.ExceptWith(onStacks);

        int firstObject = roots.Count + 1;
        long nodeCount = (long)firstObject + marks.ReachedCount;
        if (nodeCount >= Array.MaxLength)
        {
            throw new NotSupportedException($"The heap has {marks.ReachedCount:N0} live objects; a graph can hold at most {Array.MaxLength - firstObject - 1:N0}.");
        }

        LargeArray<int>? offsetStorage = null;
        LargeArray<uint>? sizeStorage = null;
        LargeArray<int>? typeStorage = null;
        EdgeWriter writer = default;
        try
        {
            offsetStorage = LargeArray<int>.Create((int)nodeCount + 1);
            sizeStorage = LargeArray<uint>.Create((int)nodeCount);
            typeStorage = LargeArray<int>.Create((int)nodeCount);
            writer = new EdgeWriter(marks, firstObject, LargeArray<int>.Create((int)Math.Min(Array.MaxLength, roots.Count + rootEdges.Count + heap.ReferenceCount)));
            Fill(heap, marks, roots.Count, rootEdges, offsetStorage.Span, sizeStorage.Span, typeStorage.Span, ref writer, out ClrType[] typeList, out Dictionary<int, long> largeSizes, cancellationToken);
            var graph = new CompressedGraph(offsetStorage.Memory, writer.Targets.Memory[..writer.Count], new Storage(offsetStorage, writer.Targets));
            return new ReferenceGraph(heap, graph, [.. roots], sizeStorage, largeSizes, typeStorage, typeList) { Left = left };
        }
        catch
        {
            // The writer's array is null when it was never created.
            foreach (IDisposable? storage in (IDisposable?[])[offsetStorage, sizeStorage, typeStorage, writer.Targets])
            {
                storage?.Dispose();
            }

            throw;
        }
    }

    /// <summary>
    /// The same nodes without the edges whose bit is set in <paramref name="removed"/> (bit <c>i</c> for edge <c>i</c>
    /// of <see cref="Graph"/>). It shares this graph's sizes, types and roots, so dispose it before this one.
    /// </summary>
    public ReferenceGraph Without(ReadOnlySpan<ulong> removed, CancellationToken cancellationToken)
    {
        LargeArray<int>? offsets = null;
        LargeArray<int>? targets = null;
        try
        {
            offsets = LargeArray<int>.Create(NodeCount + 1);
            targets = LargeArray<int>.Create(Graph.EdgeCount - CompressedGraph.CountRemoved(removed));
            Graph.CopyWithout(removed, offsets.Span, targets.Span, cancellationToken);
            var graph = new CompressedGraph(offsets.Memory, targets.Memory, new Storage(offsets, targets));
            return new ReferenceGraph(_heap, graph, _roots, _sizes, _largeSizes, _types, _typeList, ownsNodes: false);
        }
        catch
        {
            ((IDisposable?)offsets)?.Dispose();
            ((IDisposable?)targets)?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The same nodes without the references of roots that may be left on a stack (<see cref="HeapRoot.MayBeLeft"/>), to
    /// tell what keeps how much alive; null when there are none. See <see cref="Without"/> for its disposal.
    /// </summary>
    public ReferenceGraph? WithoutLeft(CancellationToken cancellationToken)
    {
        if (Left.Count == 0)
        {
            return null;
        }

        ulong[] removed = new ulong[(Graph.EdgeCount + 63) >> 6];
        foreach (int root in Left.Select(static l => l.Root).Distinct())
        {
            for (int edge = Graph.Offsets[root]; edge < Graph.Offsets[root + 1]; edge++)
            {
                if (Left.Contains((root, Graph.Targets[edge] - FirstObject)))
                {
                    removed[edge >> 6] |= 1UL << (edge & 63);
                }
            }
        }

        return Without(removed, cancellationToken);
    }

    public void Dispose()
    {
        Graph.Dispose();
        if (_ownsNodes)
        {
            ((IDisposable)_sizes).Dispose();
            ((IDisposable)_types).Dispose();
        }
    }

    private static void Fill(
        HeapGraph heap,
        ObjectMarks marks,
        int rootCount,
        List<(int Root, int Object)> rootEdges,
        Span<int> offsets,
        Span<uint> sizes,
        Span<int> types,
        ref EdgeWriter writer,
        out ClrType[] typeArray,
        out Dictionary<int, long> largeSizes,
        CancellationToken cancellationToken)
    {
        int firstObject = rootCount + 1;
        types[..firstObject].Fill(NoType);

        for (int root = 1; root < firstObject; root++)
        {
            writer.Add(root);
        }

        offsets[1] = writer.Count;
        rootEdges.Sort();
        int edge = 0;
        for (int root = 1; root < firstObject; root++)
        {
            int last = -1;
            for (; edge < rootEdges.Count && rootEdges[edge].Root == root; edge++)
            {
                if (rootEdges[edge].Object != last)
                {
                    last = rootEdges[edge].Object;
                    writer.Add(last + firstObject);
                }
            }

            offsets[root + 1] = writer.Count;
        }

        Dictionary<ulong, int> typeNumbers = [];
        List<ClrType> typeList = [];
        largeSizes = [];
        int node = firstObject;
        foreach (ulong address in marks.Reached())
        {
            if ((node & (CancellationInterval - 1)) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            ClrObject obj = heap.GetObject(address);
            if (obj.Type is { IsFree: false } type)
            {
                if (!typeNumbers.TryGetValue(type.MethodTable, out int number))
                {
                    number = typeList.Count;
                    typeNumbers.Add(type.MethodTable, number);
                    typeList.Add(type);
                }

                types[node] = number;
                ulong size = obj.Size;
                if (size >= uint.MaxValue)
                {
                    sizes[node] = uint.MaxValue;
                    largeSizes.Add(node, (long)size);
                }
                else
                {
                    sizes[node] = (uint)size;
                }

                heap.VisitChildren(obj, ref writer);
            }
            else
            {
                // A reference the marking followed to an address where the dump shows no object.
                types[node] = NoType;
            }

            offsets[++node] = writer.Count;
        }

        typeArray = [.. typeList];
    }

    /// <summary>Releases the arrays behind a graph together.</summary>
    internal sealed class Storage(params IDisposable[] parts) : IDisposable
    {
        public void Dispose()
        {
            foreach (IDisposable part in parts)
            {
                part.Dispose();
            }
        }
    }

    private struct EdgeWriter(ObjectMarks marks, int firstObject, LargeArray<int> targets) : IChildVisitor
    {
        public LargeArray<int> Targets = targets;

        public int Count;

        public void Add(int target)
        {
            if (Count == Targets.Length)
            {
                if (Count == Array.MaxLength)
                {
                    throw new NotSupportedException($"The heap has more than {Array.MaxLength:N0} references between live objects; a graph can hold at most that many.");
                }

                // Only when the marking's count was too low; it is an upper bound.
                Targets = Targets.Resize((int)Math.Min(Array.MaxLength, Math.Max(16, (long)Targets.Length * 2)));
            }

            Targets.Span[Count++] = target;
        }

        public void Visit(scoped ReadOnlySpan<ulong> children)
        {
            foreach (ulong child in children)
            {
                if (marks.IndexOf(child) is >= 0 and var index)
                {
                    Add(index + firstObject);
                }
            }
        }
    }
}

/// <summary>A root node of a <see cref="ReferenceGraph"/>.</summary>
/// <param name="Kind">What kind of root it is.</param>
/// <param name="Name"><c>Namespace.Type.Field</c> for a static or thread-static field, as <see cref="HeapRoot.Name"/> otherwise.</param>
/// <param name="Object">The object a field or GC handle references; 0 for a stack and the finalization queue.</param>
internal sealed record GraphRoot(RootKind Kind, string Name, ulong Object);
