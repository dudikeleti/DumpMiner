// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Finds the roots that keep objects of a dump alive by searching back from an object over the references of the live
/// heap. Building it walks the heap and turns its references around once; each search then visits only what reaches
/// the object. Its graph is memory-mapped when large: dispose it to release it. A search is not thread-safe.
/// </summary>
public sealed class RootIndex : IDisposable
{
    private readonly DumpSession _session;
    private readonly DumpSummary _dump;
    private readonly OutcomeReason? _reason;
    private readonly SearchState? _index;
    private bool _disposed;

    private RootIndex(DumpSession session, DumpSummary dump, OutcomeReason? reason, SearchState? index)
    {
        _session = session;
        _dump = dump;
        _reason = reason;
        _index = index;
    }

    /// <summary>Walks the heap of an open dump and indexes who references each live object.</summary>
    /// <param name="session">The open dump; it must stay open while the index is used.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <exception cref="NotSupportedException">The heap has more live objects or references than an index can number.</exception>
    /// <exception cref="IOException">The temporary folder has no room for the index.</exception>
    public static RootIndex Build(DumpSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new RootIndex(session, dump, shortfall, index: null);
        }

        using ReferenceGraph graph = ReferenceGraph.Build(new HeapGraph(session.Runtime!, cancellationToken, session: session), cancellationToken);
        return Build(session, graph, cancellationToken);
    }

    /// <summary>
    /// The index of the reference graph of <paramref name="session"/>'s heap that the caller built, and keeps: the index
    /// reverses its references and reads its heap's marks, so the heap must outlive the index.
    /// </summary>
    internal static RootIndex Build(DumpSession session, ReferenceGraph graph, CancellationToken cancellationToken)
    {
        CompressedGraph referrers = graph.Graph.Reverse(cancellationToken);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        return new RootIndex(session, dump, graph.Heap.Shortfall, new SearchState(session.Runtime!.Heap, graph.Heap, [.. graph.Roots], graph.FirstObject, referrers));
    }

    /// <summary>
    /// The roots that reach the object that starts at <paramref name="address"/>, checking the address before the heap
    /// is walked, for a single search.
    /// </summary>
    /// <param name="session">The open dump.</param>
    /// <param name="address">Where the object starts, as findings, paths and other objects' fields give it.</param>
    /// <param name="options">How many roots, and how many steps of each chain, to list.</param>
    /// <param name="cancellationToken">Cancels the walk and the search.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="UnknownObjectException">No object of the managed heap starts at <paramref name="address"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <exception cref="NotSupportedException">The heap has more live objects or references than an index can number.</exception>
    /// <exception cref="IOException">The temporary folder has no room for the index.</exception>
    public static RootPathReport Find(DumpSession session, ulong address, RootPathOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        RootPathOptions.Validate(options);
        ThrowIfNoObjectAt(session, address);
        using RootIndex index = Build(session, cancellationToken);
        return index.Find(address, options, cancellationToken);
    }

    /// <summary>
    /// What references the object that starts at <paramref name="address"/>, checking the address before the heap is
    /// walked, for a single search.
    /// </summary>
    /// <param name="session">The open dump.</param>
    /// <param name="address">Where the object starts, as findings, paths and other objects' fields give it.</param>
    /// <param name="options">Which referrers to list.</param>
    /// <param name="cancellationToken">Cancels the walk and the search.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="UnknownObjectException">No object of the managed heap starts at <paramref name="address"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <exception cref="NotSupportedException">The heap has more live objects or references than an index can number.</exception>
    /// <exception cref="IOException">The temporary folder has no room for the index.</exception>
    public static ReferrerReport FindReferrers(DumpSession session, ulong address, ReferrerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ReferrerOptions.Validate(options);
        ThrowIfNoObjectAt(session, address);
        using RootIndex index = Build(session, cancellationToken);
        return index.Referrers(address, options, cancellationToken);
    }

    /// <summary>
    /// Fails fast, before an index is built, when the dump's heap can be read and no object of it starts at
    /// <paramref name="address"/>.
    /// </summary>
    /// <exception cref="UnknownObjectException">No object of the managed heap starts at <paramref name="address"/>.</exception>
    public static void ThrowIfNoObjectAt(DumpSession session, ulong address)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (RetainedAnalysis.Shortfall(session) is null && ObjectReader.At(session.Runtime!.Heap, address) is null)
        {
            throw new UnknownObjectException(address);
        }
    }

    /// <summary>A search for what holds many objects, over this index, which must outlive it. The heap must be measurable.</summary>
    internal HolderIndex Holders(FieldSignatures signatures) => _index is { } index
        ? new HolderIndex(index.ClrHeap, index.Heap, index.Referrers, index.Roots, index.FirstObject, signatures)
        : throw new InvalidOperationException("The heap was not measured.");

    /// <summary>The roots that reach the object that starts at <paramref name="address"/>.</summary>
    /// <param name="address">Where the object starts, as findings, paths and other objects' fields give it.</param>
    /// <param name="options">How many roots, and how many steps of each chain, to list.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="UnknownObjectException">No object of the managed heap starts at <paramref name="address"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public RootPathReport Find(ulong address, RootPathOptions options, CancellationToken cancellationToken = default)
    {
        RootPathOptions.Validate(options);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_index is not { } index)
        {
            return Report(target: null, live: null, roots: null);
        }

        (ClrObject obj, ClrType type, ClrSegment segment) = ObjectReader.At(index.ClrHeap, address) ?? throw new UnknownObjectException(address);
        HeapObject target = ObjectReader.Describe(obj, type, segment);
        int node = ReferenceGraph.NodeOf(index.Heap.Marks, index.FirstObject, address);
        if (node < 0)
        {
            return Report(target, Unreached, new RootPaths(0, Skip: 0, Truncated: false, []));
        }

        Span<int> toward = index.Toward.Span;
        Span<int> queue = index.Queue.Span;
        int visited = 0;
        try
        {
            List<(int Node, int Distance)> reaching = RootsReaching(index.Referrers, index.FirstObject, node, toward, queue, ref visited, cancellationToken);
            ListPage page = ListPage.Of(reaching.Count, options.Skip, options.MaxPaths);
            (int Node, int Distance)[] listed = [.. reaching
                .OrderBy(r => r.Distance)
                .ThenBy(r => index.Root(r.Node).Kind)
                .ThenBy(r => index.Root(r.Node).Name, StringComparer.Ordinal)
                .ThenBy(r => r.Node)
                .Skip(page.Skip)
                .Take(page.Count)];
            List<RootPath> paths = new(listed.Length);
            foreach ((int root, int distance) in listed)
            {
                RootPath path = Path(index, root, distance, node, toward, options.MaxSteps, cancellationToken);
                paths.Add(index.Root(root) is { Kind: RootKind.Stack } stack && index.Heap.StackThreads.TryGetValue(stack.Name, out ClrThread? thread)
                    ? WithStackSlots(path, index, thread, node, toward, cancellationToken)
                    : path);
            }

            return Report(target, reaching.Count > 0 ? true : Unreached, new RootPaths(page.Total, page.Skip, page.Truncated, paths));
        }
        finally
        {
            // Only the nodes the search met were written: clear them for the next search instead of the whole array.
            foreach (int met in queue[..visited])
            {
                toward[met] = 0;
            }
        }
    }

    /// <summary>What references the object that starts at <paramref name="address"/>.</summary>
    /// <param name="address">Where the object starts, as findings, paths and other objects' fields give it.</param>
    /// <param name="options">Which referrers to list.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="UnknownObjectException">No object of the managed heap starts at <paramref name="address"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public ReferrerReport Referrers(ulong address, ReferrerOptions options, CancellationToken cancellationToken = default)
    {
        ReferrerOptions.Validate(options);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_index is not { } index)
        {
            return ReferrerReport(target: null, live: null, roots: null, referrers: null);
        }

        (ClrObject obj, ClrType type, ClrSegment segment) = ObjectReader.At(index.ClrHeap, address) ?? throw new UnknownObjectException(address);
        HeapObject target = ObjectReader.Describe(obj, type, segment);
        int node = ReferenceGraph.NodeOf(index.Heap.Marks, index.FirstObject, address);
        if (node < 0)
        {
            return ReferrerReport(target, Unreached, roots: null, referrers: null);
        }

        // An object that references the target twice has two edges to it; each referrer is counted once.
        SortedSet<int> rootNodes = [];
        SortedSet<int> objectNodes = [];
        ReadOnlySpan<int> offsets = index.Referrers.Offsets;
        ReadOnlySpan<int> sources = index.Referrers.Targets;
        for (int edge = offsets[node]; edge < offsets[node + 1]; edge++)
        {
            int referrer = sources[edge];
            if (referrer == ReferenceGraph.VirtualRoot)
            {
                continue;
            }

            if (referrer < index.FirstObject)
            {
                rootNodes.Add(referrer);
            }
            else
            {
                objectNodes.Add(referrer);
            }
        }

        PathRoot[] roots = [.. rootNodes
            .Select(index.Root)
            .Select(r => new PathRoot { Kind = r.Kind, Name = r.Name })
            .OrderBy(r => r.Kind)
            .ThenBy(r => r.Name, StringComparer.Ordinal)];

        // Nodes are in address order, so the referrers of each type stay in address order.
        var referrers = new List<(ulong Address, string Type)>(objectNodes.Count);
        foreach (int referrer in objectNodes)
        {
            if ((referrers.Count & 0x3FFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            ulong referrerAddress = ReferenceGraph.AddressOf(index.Heap.Marks, index.FirstObject, referrer);
            referrers.Add((referrerAddress, index.ClrHeap.GetObjectType(referrerAddress)?.DisplayName ?? HeapGraph.UnknownType));
        }

        ReferrerTypeCount[] byType = [.. referrers
            .CountBy(r => r.Type, StringComparer.Ordinal)
            .Select(c => new ReferrerTypeCount(c.Key, c.Value))
            .OrderByDescending(c => c.Count)
            .ThenBy(c => c.Type, StringComparer.Ordinal)];
        Dictionary<string, int> rank = byType.Select((c, i) => (c.Type, i)).ToDictionary(c => c.Type, c => c.i, StringComparer.Ordinal);
        (ulong Address, string Type)[] matching = [.. referrers
            .Where(r => options.Type is null || string.Equals(r.Type, options.Type, StringComparison.Ordinal))
            .OrderBy(r => rank[r.Type])
            .ThenBy(r => r.Address)];
        ListPage page = ListPage.Of(matching.Length, options.Skip, options.Top);
        Referrer[] items = [.. matching.Skip(page.Skip).Take(page.Count).Select(r => DescribeReferrer(index.ClrHeap, r.Address, r.Type, address))];
        var list = new ReferrerList(referrers.Count, byType, options.Type, page.Total, page.Skip, page.Truncated, items);
        return ReferrerReport(target, live: true, roots, list);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _index?.Dispose();
    }

    /// <summary>
    /// The root nodes from which <paramref name="target"/> can be reached, each with its distance in edges, nearest
    /// first. For each node met, <paramref name="toward"/> gets one more than the next node on a shortest chain to the
    /// target, and <paramref name="queue"/> lists the nodes met up to <paramref name="visited"/>, also when the search
    /// is cancelled; <paramref name="toward"/> must be zero, and both as long as the graph has nodes.
    /// </summary>
    /// <param name="referrers">The reversed graph: the edges of each node lead to the nodes that reference it.</param>
    /// <param name="firstObject">The first object node; the nodes before it are the virtual root and the roots.</param>
    /// <param name="target">The object node.</param>
    /// <param name="toward">Gets the chains back to the target.</param>
    /// <param name="queue">Room for the search.</param>
    /// <param name="visited">Gets the number of nodes met.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    internal static List<(int Node, int Distance)> RootsReaching(CompressedGraph referrers, int firstObject, int target, Span<int> toward, Span<int> queue, ref int visited, CancellationToken cancellationToken)
    {
        List<(int Node, int Distance)> roots = [];
        ReadOnlySpan<int> offsets = referrers.Offsets;
        ReadOnlySpan<int> sources = referrers.Targets;
        toward[target] = target + 1;
        queue[0] = target;
        visited = 1;
        int head = 0;
        int levelEnd = 1;
        int distance = 0;
        while (head < visited)
        {
            if (head == levelEnd)
            {
                distance++;
                levelEnd = visited;
            }

            if ((head & 0x3FFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int current = queue[head++];
            if (current < firstObject)
            {
                // A root ends the chain: its only referrer is the virtual root.
                roots.Add((current, distance));
                continue;
            }

            for (int edge = offsets[current]; edge < offsets[current + 1]; edge++)
            {
                int referrer = sources[edge];
                if (referrer != ReferenceGraph.VirtualRoot && toward[referrer] == 0)
                {
                    toward[referrer] = current + 1;
                    queue[visited++] = referrer;
                }
            }
        }

        return roots;
    }

    /// <summary>
    /// Adds to the path of a thread's stack each reference its frames hold, as the garbage collector reports them, that
    /// reaches the target: the heap's index counts every word of the stack that holds an object's address, which finds
    /// the thread but not the frame. A reference reaches the target when the search back from it met its object.
    /// </summary>
    private RootPath WithStackSlots(RootPath path, SearchState index, ClrThread thread, int target, ReadOnlySpan<int> toward, CancellationToken cancellationToken)
    {
        path = path with { Thread = ClrMapping.Thread(thread) };
        StackWalk walk = StackWalk.Read(_session, _session.Runtime!, thread, withNative: true);
        if (walk.Roots is null)
        {
            return path with { StackSlotsNote = walk.RootsNote };
        }

        List<StackRootSlot> slots = [];
        List<int> unreported = [];
        HashSet<(ulong, ulong)> seen = [];
        for (int i = 0; i < walk.Frames.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClrStackFrame frame = walk.Frames[i];
            // A frame the library walks twice at one place holds the same references.
            if (!seen.Add((frame.StackPointer, frame.InstructionPointer)))
            {
                continue;
            }

            if (walk.RootsNoteOf(frame) == FrameRootsNote.GCInformationMissing)
            {
                unreported.Add(walk.PositionOf(i, _session, cancellationToken));
            }

            foreach (ClrStackRoot root in walk.RootsOf(frame)!.OrderBy(r => r.Address))
            {
                int node = root.Object.IsValid ? ReferenceGraph.NodeOf(index.Heap.Marks, index.FirstObject, root.Object.Address) : -1;
                if (node < 0 || toward[node] == 0)
                {
                    continue;
                }

                int length = 1;
                for (int next = node; next != target; next = toward[next] - 1)
                {
                    length++;
                }

                slots.Add(new StackRootSlot
                {
                    // Numbered as the stack report numbers it, native frames included.
                    FrameIndex = walk.PositionOf(i, _session, cancellationToken),
                    Frame = StackReport.FrameName(_session.Dac, frame),
                    Method = frame.Method is { } method ? ClrMapping.Method(method) : null,
                    StackPointer = Hex.Address(frame.StackPointer),
                    InstructionPointer = Hex.Address(frame.InstructionPointer),
                    Root = StackReport.Root(root),
                    RootsNote = walk.RootsNoteOf(frame),
                    Length = length,
                });
            }
        }

        return path with { StackSlots = slots, UnreportedFrames = unreported };
    }

    // Describes only the steps that are listed; the signature needs the type of every step.
    private static RootPath Path(SearchState index, int rootNode, int length, int target, ReadOnlySpan<int> toward, int maxSteps, CancellationToken cancellationToken)
    {
        var chain = new ulong[length];
        var types = new string[length];
        int step = 0;
        for (int node = toward[rootNode] - 1; ; node = toward[node] - 1)
        {
            if ((step & 0x3FF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            ulong address = ReferenceGraph.AddressOf(index.Heap.Marks, index.FirstObject, node);
            chain[step] = address;
            types[step++] = index.ClrHeap.GetObjectType(address)?.DisplayName ?? HeapGraph.UnknownType;
            if (node == target)
            {
                break;
            }
        }

        GraphRoot graphRoot = index.Root(rootNode);
        var root = new HeapRoot(graphRoot.Kind, graphRoot.Name, chain[0]);
        var pathRoot = new PathRoot { Kind = root.Kind, Name = root.Name };
        string signature = OwnerSignature.Compute(root.Kind, root.Name, types);
        if (maxSteps == 0 || length <= maxSteps)
        {
            return new RootPath { Root = pathRoot, Length = length, Steps = index.Heap.DescribePath(root, chain, title: string.Empty).Steps, OmittedAfter = null, Signature = signature, Thread = null, StackSlots = null, StackSlotsNote = null, UnreportedFrames = null };
        }

        // The step before the first one listed near the object names the field that references it; it is dropped.
        int nearRoot = maxSteps / 3;
        int nearObject = maxSteps - nearRoot;
        IReadOnlyList<PathStep> fromRoot = index.Heap.DescribePath(root, chain.AsSpan(0, nearRoot).ToArray(), title: string.Empty).Steps;
        IReadOnlyList<PathStep> toObject = index.Heap.DescribePath(root, chain.AsSpan(length - nearObject - 1).ToArray(), title: string.Empty).Steps;
        return new RootPath { Root = pathRoot, Length = length, Steps = [.. fromRoot, .. toObject.Skip(1)], OmittedAfter = nearRoot, Signature = signature, Thread = null, StackSlots = null, StackSlotsNote = null, UnreportedFrames = null };
    }

    // How the referrer holds the target: the first reference to it decides the kind, field and index; all count as slots.
    private static Referrer DescribeReferrer(ClrHeap heap, ulong address, string typeName, ulong target)
    {
        ClrObject obj = heap.GetObject(address);
        ClrSegment? segment = heap.GetSegmentByAddress(address);
        ReferenceKind kind = obj.Type?.IsArray == true ? ReferenceKind.Element : ReferenceKind.Field;
        string? field = null;
        int? index = null;
        int slots = 0;
        if (obj.Type is { } type)
        {
            foreach (ClrReference reference in obj.EnumerateReferencesWithFields(carefully: true, considerDependantHandles: true))
            {
                if (reference.Object.Address != target)
                {
                    continue;
                }

                if (slots++ > 0)
                {
                    continue;
                }

                (kind, field, index) = reference switch
                {
                    { IsDependentHandle: true } => (ReferenceKind.DependentHandle, null, null),
                    { IsArrayElement: true } => Element(obj, type, reference),
                    _ => (ReferenceKind.Field, FieldAt(type, reference.Offset), (int?)null),
                };
            }
        }

        return new Referrer
        {
            Address = Hex.Address(address),
            Type = typeName,
            Size = checked((long)obj.Size),
            Generation = segment is null ? null : ObjectReader.Generation(segment, address),
            Kind = kind,
            Field = field,
            Index = index,
            Slots = Math.Max(1, slots),
        };
    }

    // ClrMD counts a reference's offset from the end of the method table pointer, as field offsets are counted, and
    // takes that pointer's size from its own process. It names no field for an array's struct element: the field is
    // found from the offset within the element.
    private static (ReferenceKind, string?, int?) Element(ClrObject obj, ClrType type, ClrReference reference)
    {
        ulong slot = obj.Address + (ulong)IntPtr.Size + (ulong)reference.Offset;
        ulong first = type.GetArrayElementAddress(obj.Address, 0);
        if (type.ComponentSize <= 0 || first == 0 || slot < first)
        {
            return (ReferenceKind.Element, null, null);
        }

        ulong offset = slot - first;
        int index = (int)(offset / (ulong)type.ComponentSize);
        string? field = type.ComponentType is { IsValueType: true } element ? FieldAt(element, (int)(offset % (ulong)type.ComponentSize)) : null;
        return (ReferenceKind.Element, field, index);
    }

    // The reference field at an offset from where a type's fields start, a field of a struct held inline as
    // outer.inner; null when no declared field holds a reference there. ClrMD names the field that starts last at or
    // before the offset instead, so a reference in the data a runtime async continuation keeps after its declared
    // fields would read as one of them.
    private static string? FieldAt(ClrType type, int offset)
    {
        foreach (ClrInstanceField field in type.Fields)
        {
            if (field.IsObjectReference && field.Offset == offset)
            {
                return HeapGraph.FieldName(field.Name);
            }

            if (field is { ElementType: ClrElementType.Struct, Type: { } inner } && offset >= field.Offset && FieldAt(inner, offset - field.Offset) is { } rest)
            {
                return $"{HeapGraph.FieldName(field.Name)}.{rest}";
            }
        }

        return null;
    }

    // Whether an object that no root reaches is live: what the dump lost can have reached it.
    private bool? Unreached => _reason == OutcomeReason.DumpDamaged ? null : false;

    private ReferrerReport ReferrerReport(HeapObject? target, bool? live, IReadOnlyList<PathRoot>? roots, ReferrerList? referrers) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Dump = _dump,
        Status = RetainedAnalysis.StatusOf(_dump, _reason),
        ReasonCode = _reason,
        Target = target,
        Live = live,
        UnscannedThreadStacks = _index?.Heap.UnscannedStacks,
        Roots = roots,
        Referrers = referrers,
    };

    private RootPathReport Report(HeapObject? target, bool? live, RootPaths? roots) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Dump = _dump,
        Status = RetainedAnalysis.StatusOf(_dump, _reason),
        ReasonCode = _reason,
        Target = target,
        Live = live,
        UnscannedThreadStacks = _index?.Heap.UnscannedStacks,
        Roots = roots,
    };

    // What a search reads. The forward graph is not kept: the roots, the object marks and the reversed graph are enough.
    private sealed class SearchState(ClrHeap clrHeap, HeapGraph heap, GraphRoot[] roots, int firstObject, CompressedGraph referrers) : IDisposable
    {
        private LargeArray<int>? _toward;
        private LargeArray<int>? _queue;

        public ClrHeap ClrHeap { get; } = clrHeap;

        public HeapGraph Heap { get; } = heap;

        public int FirstObject { get; } = firstObject;

        public CompressedGraph Referrers { get; } = referrers;

        // Allocated on the first search and kept, so each search costs what it visits, not the size of the heap.
        public LargeArray<int> Toward => _toward ??= LargeArray<int>.Create(Referrers.NodeCount);

        public LargeArray<int> Queue => _queue ??= LargeArray<int>.Create(Referrers.NodeCount);

        public GraphRoot[] Roots { get; } = roots;

        public GraphRoot Root(int node) => Roots[node - 1];

        public void Dispose()
        {
            ((IDisposable?)_toward)?.Dispose();
            ((IDisposable?)_queue)?.Dispose();
            Referrers.Dispose();
        }
    }
}
