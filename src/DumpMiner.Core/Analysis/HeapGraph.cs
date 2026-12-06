// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Analysis;

/// <summary>
/// The live objects of the managed heap, found once per analysis and shared by every heap rule. Objects are followed
/// from static and thread-static fields, strong GC handles and the finalization queue, then from every register and
/// stack word of a thread that holds the address of an object. For each live object it records whether more than one
/// reference points to it, which proves what a single owner keeps alive. Not thread-safe: queries fill caches.
/// </summary>
internal sealed class HeapGraph
{
    /// <summary>Collections and multicast delegates with fewer items are not recorded.</summary>
    internal const int MinContainerItems = 16;

    internal const string UnknownType = "(unknown type)";

    private const int CancellationInterval = 4096;
    private const int MaxPathSearch = 1_000_000;
    private const ulong MaxStackBytes = 64 * 1024 * 1024;
    private const int PageSize = 4096;

    // The smallest object of a program on the large object heap: an array of 1,000 doubles on 32-bit .NET Framework.
    // The runtime's own smaller arrays there hold static fields and get no owner.
    private const ulong MinLargeObjectBytes = 8000;

    // References are followed this many at a time, so a huge array never floods the work stack.
    private const int ArrayChunk = 4096;

    // Retained keeps the size of every subtree at least this large, so the sizes inside a walked subtree are free.
    private const long MinCachedSubtree = 1024 * 1024;
    private const int MaxCachedSubtrees = 1_000_000;

    private const int Unvisited = -1;
    private const int Done = int.MaxValue;

    private readonly ClrHeap _heap;
    private readonly IDataReader _reader;
    private readonly int _pointerSize;
    private readonly ObjectMarks _marks;
    private readonly ulong[] _staticSlots;
    private readonly ulong[] _chunk = new ulong[ArrayChunk];
    private readonly List<HeapRoot> _roots = [];
    private readonly List<HeapRoot> _rootReferences = [];
    private readonly List<HeapDelegate> _delegates = [];
    private readonly List<HeapCollection> _collections = [];
    private readonly HashSet<ulong> _staticStorage = [];
    private readonly List<ClrThread> _unscannedThreads = [];
    private readonly Dictionary<ulong, Shape> _shapes = [];
    private readonly List<ClrType> _instantiations = [];
    private readonly Dictionary<ulong, HeapRetention> _retained = [];
    private readonly Dictionary<ulong, long> _subtreeBytes = [];
    private readonly Dictionary<ulong, HeapRoot> _largeObjectOwners = [];
    private readonly Dictionary<ulong, TypeTally>? _census;
    private readonly CancellationToken _cancellationToken;
    private ThreadStaticDefinitions? _threadStatics;
    private ClrType? _lastType;
    private Shape _lastShape;
    private long _steps;

    /// <param name="runtime">The runtime whose heap to follow.</param>
    /// <param name="cancellationToken">Cancels the walk and later queries.</param>
    /// <param name="takeCensus">Whether to count the live objects of each type, for <see cref="Census"/>.</param>
    internal HeapGraph(ClrRuntime runtime, CancellationToken cancellationToken, bool takeCensus = false)
    {
        _heap = runtime.Heap;
        _census = takeCensus ? [] : null;
        _reader = runtime.DataTarget.DataReader;
        _pointerSize = _reader.PointerSize;
        _cancellationToken = cancellationToken;
        _marks = new ObjectMarks(_heap.Segments.Select(static s => s.ObjectRange), _pointerSize);

        _threadStatics = new ThreadStaticDefinitions([], []);
        List<(HeapRoot Root, ulong Slot)> statics = [.. StaticRoots(runtime, _threadStatics, cancellationToken)];
        _staticSlots = [.. statics.Select(static s => s.Slot).Order()];
        Stack<MarkFrame> pending = new();
        foreach (HeapRoot root in statics.Select(static s => s.Root).Concat(HandleRoots(runtime)).Concat(FinalizerRoots(_heap)))
        {
            _rootReferences.Add(root);
            Mark(root, pending);
        }

        AddStackRoots(runtime, pending);
        AddInstantiationThreadStaticRoots(runtime, pending);
    }

    /// <summary>Bytes of the live objects.</summary>
    public long LiveBytes { get; private set; }

    /// <summary>Number of live objects.</summary>
    internal long LiveObjects { get; private set; }

    /// <summary>The number and bytes of the live objects of each type; null unless the graph was built to take a census.</summary>
    internal IEnumerable<TypeTally>? Census => _census?.Values;

    /// <summary>
    /// Live threads whose registers or stack the dump does not hold. Their references are not counted: an object only
    /// they hold is missed, and an object they share can look owned by its other referrer.
    /// </summary>
    internal IReadOnlyList<ClrThread> UnscannedThreads => _unscannedThreads;

    /// <summary>Threads the runtime still lists as live that had exited when the dump was written.</summary>
    internal int ExitedThreads { get; private set; }

    /// <summary>
    /// The roots objects were first reached from, in order: static fields, thread-static fields, strong GC handles, the
    /// finalization queue, thread stacks, then the thread-static fields of generic types' instantiations. Each live
    /// object belongs to the first root that reached it.
    /// </summary>
    internal IReadOnlyList<HeapRoot> Roots => _roots;

    /// <summary>
    /// Every reference from a root to an object, in the order of <see cref="Roots"/>: unlike <see cref="Roots"/>, also
    /// the references to objects an earlier root reached. A thread's stack counts once per object it references.
    /// </summary>
    internal IReadOnlyList<HeapRoot> RootReferences => _rootReferences;

    /// <summary>References the marking followed from live objects to non-null addresses, an upper bound of the edges between live objects.</summary>
    internal long ReferenceCount { get; private set; }

    /// <summary>Which objects are live: <see cref="ObjectMarks.IsReached"/> is true for the address of each live object.</summary>
    internal ObjectMarks Marks => _marks;

    /// <summary>Live multicast delegates with at least <see cref="MinContainerItems"/> targets.</summary>
    internal IReadOnlyList<HeapDelegate> MulticastDelegates => _delegates;

    /// <summary>Live recognized collections with at least <see cref="MinContainerItems"/> items.</summary>
    internal IReadOnlyList<HeapCollection> Collections => _collections;

    /// <summary>
    /// True when exactly one reference to the object exists: from one field or array element of a live object, from
    /// one static field, GC handle or stack word, or from the finalization queue.
    /// </summary>
    internal bool HasSingleReferrer(ulong address) => _marks.IsSingle(address);

    /// <summary>True when the object is live: a root references it, directly or through other live objects.</summary>
    internal bool IsLive(ulong address) => _marks.IsReached(address);

    /// <summary>The root through which the marking first reached a live object of the large object heap; null for any other object.</summary>
    internal HeapRoot? LargeObjectOwner(ulong address) => _largeObjectOwners.GetValueOrDefault(address);

    /// <summary>An array, a multicast delegate or a recognized collection: an object that holds many others.</summary>
    internal bool IsContainer(ClrType type) => type.IsArray || ShapeOf(type) is { Delegate: not null } or { Collection: not null };

    /// <summary>An array in which the runtime stores static fields; its references are the static fields themselves.</summary>
    internal bool IsStaticStorage(ulong address) => _staticStorage.Contains(address);

    internal ClrObject GetObject(ulong address) => _heap.GetObject(address);

    /// <summary>
    /// What the object keeps alive by itself: the object, and every object reachable from it through objects that
    /// have a single referrer. Freeing the object frees at least this much; memory it shares with another owner is
    /// not counted.
    /// </summary>
    internal HeapRetention Retained(ulong address)
    {
        if (_retained.TryGetValue(address, out HeapRetention known))
        {
            return known;
        }

        // Post-order walk, so each subtree's size is known when its root is left and the large ones can be kept.
        Dictionary<ClrType, long> bytesByType = [];
        List<OwnedFrame> stack = [new(address, Parent: -1)];
        long total = 0;
        while (stack.Count > 0)
        {
            ThrowIfCancellationDue();
            int index = stack.Count - 1;
            OwnedFrame frame = stack[index];
            if (frame.Next == Done)
            {
                stack.RemoveAt(index);
                if (frame.Bytes >= MinCachedSubtree && _subtreeBytes.Count < MaxCachedSubtrees)
                {
                    _subtreeBytes[frame.Address] = frame.Bytes;
                }

                if (frame.Parent < 0)
                {
                    total = frame.Bytes;
                }
                else
                {
                    CollectionsMarshal.AsSpan(stack)[frame.Parent].Bytes += frame.Bytes;
                }

                continue;
            }

            if (frame.Next == Unvisited)
            {
                ClrObject obj = _heap.GetObject(frame.Address);
                if (obj.Type is not { IsFree: false } type)
                {
                    stack[index] = frame with { Next = Done };
                    continue;
                }

                long size = (long)obj.Size;
                CollectionsMarshal.GetValueRefOrAddDefault(bytesByType, type, out _) += size;
                frame.Bytes = size;
                if (!type.ContainsPointers)
                {
                    stack[index] = frame with { Next = Done };
                    continue;
                }

                frame.Next = 0;
                frame.References = ReferencesOf(obj, type);
            }

            ReadOnlySpan<ulong> children = NextReferences(frame.Address, ref frame.Next, frame.References, out _);
            stack[index] = frame;
            foreach (ulong child in children)
            {
                if (child != 0 && child != address && child != frame.Address && _marks.IsSingle(child))
                {
                    stack.Add(new(child, index));
                }
            }
        }

        var retention = new HeapRetention(total, bytesByType.Count == 0 ? null : bytesByType.MaxBy(static t => t.Value).Key);
        _retained.Add(address, retention);
        return retention;
    }

    /// <summary>The bytes <see cref="Retained"/> counts, free for any large part of a subtree already walked.</summary>
    internal long RetainedBytes(ulong address) => _subtreeBytes.TryGetValue(address, out long bytes) ? bytes : Retained(address).Bytes;

    /// <summary>
    /// True when the object, or an object that only it keeps alive (one that <see cref="Retained"/> counts), references
    /// <paramref name="target"/>; false when none of the first <paramref name="maxReferences"/> references read from them,
    /// closest objects first, does.
    /// </summary>
    internal bool OwnsReferenceTo(ulong owner, ulong target, int maxReferences)
    {
        HashSet<ulong> seen = [owner];
        Queue<ulong> pending = new([owner]);
        int read = 0;
        while (pending.TryDequeue(out ulong current))
        {
            ClrObject obj = _heap.GetObject(current);
            if (obj.Type is not { ContainsPointers: true })
            {
                continue;
            }

            foreach (ulong child in obj.EnumerateReferenceAddresses(carefully: true, considerDependantHandles: true))
            {
                ThrowIfCancellationDue();
                if (child == target)
                {
                    return true;
                }

                if (++read == maxReferences)
                {
                    return false;
                }

                if (_marks.IsSingle(child) && seen.Add(child))
                {
                    pending.Enqueue(child);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// A shortest chain of references from <paramref name="from"/> to <paramref name="to"/>, both included; null when
    /// none is found among the first million objects searched.
    /// </summary>
    internal IReadOnlyList<ulong>? FindPath(ulong from, ulong to)
    {
        Dictionary<ulong, ulong> referrers = new() { [from] = 0 };
        Queue<ulong> pending = new([from]);
        while (from != to && pending.TryDequeue(out ulong current))
        {
            ClrObject obj = _heap.GetObject(current);
            if (obj.Type is not { ContainsPointers: true })
            {
                continue;
            }

            foreach (ulong child in obj.EnumerateReferenceAddresses(carefully: true, considerDependantHandles: true))
            {
                ThrowIfCancellationDue();
                if (referrers.Count >= MaxPathSearch)
                {
                    return null;
                }

                if (_marks.IsReached(child) && referrers.TryAdd(child, current))
                {
                    if (child == to)
                    {
                        pending.Clear();
                        break;
                    }

                    pending.Enqueue(child);
                }
            }
        }

        if (!referrers.ContainsKey(to))
        {
            return null;
        }

        List<ulong> path = [];
        for (ulong step = to; step != 0; step = referrers[step])
        {
            path.Add(step);
        }

        path.Reverse();
        return path;
    }

    /// <summary>The field of a non-array object that references <paramref name="target"/>; null when there is none.</summary>
    internal ClrInstanceField? FieldTo(ulong referrer, ulong target)
    {
        ClrObject obj = _heap.GetObject(referrer);
        if (obj.Type is not { IsArray: false, ContainsPointers: true })
        {
            return null;
        }

        foreach (ClrReference reference in obj.EnumerateReferencesWithFields(carefully: true, considerDependantHandles: false))
        {
            if (reference.Object.Address == target)
            {
                return reference.Field;
            }
        }

        return null;
    }

    /// <summary>
    /// The field of <paramref name="referrer"/> that references <paramref name="target"/>, as a field subject ID
    /// (<c>Namespace.Type.Field</c>); null for an array element or when it cannot be found.
    /// </summary>
    internal string? FieldId(ulong referrer, ulong target) =>
        FieldTo(referrer, target) is { ContainingType.Name: { } type } field ? $"{type}.{FieldName(field.Name)}" : null;

    /// <summary>Describes a chain of references from a root, naming the field behind each step.</summary>
    internal ObjectPathEvidence DescribePath(HeapRoot root, IReadOnlyList<ulong> path, string title)
    {
        List<PathStep> steps = new(path.Count);
        for (int i = 0; i < path.Count; i++)
        {
            steps.Add(new PathStep
            {
                Address = Hex.Address(path[i]),
                Type = _heap.GetObjectType(path[i])?.Name ?? UnknownType,
                Field = i == 0 ? null : FieldTo(path[i - 1], path[i]) is { } field ? FieldName(field.Name) : null,
            });
        }

        var pathRoot = new PathRoot { Kind = root.Kind, Name = root.Name };
        return new ObjectPathEvidence { Title = title, Root = pathRoot, Steps = steps, Signature = OwnerSignature.Compute(pathRoot, steps) };
    }

    /// <summary>A compiler-generated backing field <c>&lt;Name&gt;k__BackingField</c> is named after its property.</summary>
    internal static string FieldName(string? name) => name switch
    {
        null => "?",
        ['<', .. var rest] when rest.IndexOf(">k__BackingField", StringComparison.Ordinal) is var end and > 0 => rest[..end],
        _ => name,
    };

    // Static fields, then [ThreadStatic] fields. ClrMD lists no root for the value a thread holds in a [ThreadStatic]
    // field, which keeps it alive while the thread runs, so each such value is a root of its own. A module lists one
    // type per definition, so the thread-static fields of a generic type are only recorded here, for its instantiations.
    private static IEnumerable<(HeapRoot Root, ulong Slot)> StaticRoots(ClrRuntime runtime, ThreadStaticDefinitions threadStatics, CancellationToken cancellationToken)
    {
        List<(string Name, ClrThreadStaticField Field)> threadStaticFields = [];
        bool firstDomain = true;
        foreach (ClrAppDomain domain in runtime.AppDomains)
        {
            foreach (ClrModule module in runtime.EnumerateModules())
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (ClrType type in module.EnumerateTypesWithStaticFields())
                {
                    foreach (ClrStaticField field in type.StaticFields)
                    {
                        if (field.IsObjectReference && field.IsInitialized(domain) && field.ReadObject(domain) is { IsValid: true } value)
                        {
                            yield return (new HeapRoot(RootKind.StaticField, $"{type.Name}.{FieldName(field.Name)}", value.Address), field.GetAddress(domain));
                        }
                    }

                    if (firstDomain && type.ThreadStaticFields.Any(static f => f.IsObjectReference))
                    {
                        threadStatics.Types.Add(type.MethodTable);
                        threadStatics.Definitions.Add((module.Address, type.MetadataToken));
                        threadStaticFields.AddRange(type.ThreadStaticFields.Where(static f => f.IsObjectReference).Select(f => ($"{type.Name}.{FieldName(f.Name)}", f)));
                    }
                }
            }

            firstDomain = false;
        }

        foreach (ClrThread thread in runtime.Threads.Where(static t => t.IsAlive))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach ((string name, ClrThreadStaticField field) in threadStaticFields)
            {
                if (field.IsInitialized(thread) && field.ReadObject(thread) is { IsValid: true } value)
                {
                    yield return (new HeapRoot(RootKind.ThreadStatic, name, value.Address), field.GetAddress(thread));
                }
            }
        }
    }

    // The instantiations of generic types with thread-static fields are found among the types of the live objects, so
    // their values are roots after all the others. A thread keeps its values in an array on the heap. Before .NET 9 a GC
    // handle holds that array, so marking has followed the slot already. From .NET 9 on no root the dump lists reaches
    // it, so the slot is a root of its own, also of a value something else reached. An instantiation with no live
    // object is missed.
    private void AddInstantiationThreadStaticRoots(ClrRuntime runtime, Stack<MarkFrame> pending)
    {
        ClrThread[] threads = [.. runtime.Threads.Where(static t => t.IsAlive)];
        for (int i = 0; i < _instantiations.Count; i++)
        {
            ClrType type = _instantiations[i];
            foreach (ClrThreadStaticField field in type.ThreadStaticFields.Where(static f => f.IsObjectReference))
            {
                foreach (ClrThread thread in threads)
                {
                    ThrowIfCancellationDue();
                    if (field.IsInitialized(thread) && field.ReadObject(thread) is { IsValid: true } value && !InReachedObject(field.GetAddress(thread)))
                    {
                        var root = new HeapRoot(RootKind.ThreadStatic, $"{type.Name}.{FieldName(field.Name)}", value.Address);
                        _rootReferences.Add(root);
                        Mark(root, pending);
                    }
                }
            }
        }

        _threadStatics = null;
    }

    private bool InReachedObject(ulong address) =>
        _heap.GetSegmentByAddress(address) is not null &&
        _heap.FindPreviousObjectOnSegment(address + 1) is { IsValid: true } start &&
        _marks.IsReached(start.Address) &&
        start.Address + start.Size > address;

    private static IEnumerable<HeapRoot> HandleRoots(ClrRuntime runtime) =>
        runtime.EnumerateHandles()
            .Where(static h => h.IsStrong && h.Object.IsValid)
            .Select(static h => new HeapRoot(RootKind.Handle, $"{HandleName(h.HandleKind)} to {h.Object.Type?.Name ?? UnknownType}", h.Object.Address));

    private static IEnumerable<HeapRoot> FinalizerRoots(ClrHeap heap) =>
        heap.EnumerateFinalizerRoots()
            .Where(static r => r.Object.IsValid)
            .Select(static r => new HeapRoot(RootKind.FinalizerQueue, "finalization queue", r.Object.Address));

    private static string HandleName(ClrHandleKind kind) => kind switch
    {
        ClrHandleKind.Pinned => "pinned handle",
        ClrHandleKind.AsyncPinned => "async pinned handle",
        ClrHandleKind.RefCounted => "ref-counted handle",
        ClrHandleKind.SizedRef => "sized-ref handle",
        _ => "strong handle",
    };

    private void Mark(HeapRoot root, Stack<MarkFrame> pending)
    {
        if (_marks.AddReference(root.Object) != Reach.First)
        {
            return;
        }

        _roots.Add(root);

        // A stack word can be stale, so the objects it leads to are checked before they are followed.
        bool checkChildren = root.Kind == RootKind.Stack;
        pending.Push(new MarkFrame(root.Object, Referrer: 0, Unvisited));
        while (pending.TryPop(out MarkFrame frame))
        {
            ThrowIfCancellationDue();
            ulong address = frame.Address;
            if (frame.Next == Unvisited)
            {
                ClrObject obj = _heap.GetObject(address);
                if (obj.Type is not { IsFree: false } type)
                {
                    continue;
                }

                ulong size = obj.Size;
                LiveBytes += (long)size;
                LiveObjects++;
                if (_census is not null)
                {
                    ref TypeTally tally = ref CollectionsMarshal.GetValueRefOrAddDefault(_census, type.MethodTable, out bool known);
                    tally = known ? tally with { Count = tally.Count + 1, Bytes = tally.Bytes + (long)size } : new TypeTally(type, 1, (long)size);
                }

                Record(obj, size, type, root, frame.Referrer);
                if (!type.ContainsPointers)
                {
                    continue;
                }

                frame = frame with { Next = 0, References = ReferencesOf(obj, type) };
                if (frame.References is null && HoldsStaticSlot(obj))
                {
                    _staticStorage.Add(address);
                }
            }

            int next = frame.Next;
            ReadOnlySpan<ulong> children = NextChildren(address, ref next, frame.References);
            if (next != Done)
            {
                pending.Push(frame with { Next = next });
            }

            ReferenceCount += children.Length;
            foreach (ulong child in children)
            {
                if ((!checkChildren || IsObject(child)) && _marks.AddReference(child) == Reach.First)
                {
                    pending.Push(new MarkFrame(child, address, Unvisited));
                }
            }
        }
    }

    /// <summary>
    /// Calls <paramref name="visitor"/> with every reference the marking follows from an object, a chunk at a time:
    /// not null, not to itself, and not a static field's slot in the runtime's storage for static fields.
    /// </summary>
    internal void VisitChildren<TVisitor>(ClrObject obj, ref TVisitor visitor)
        where TVisitor : struct, IChildVisitor
    {
        if (obj.Type is not { IsFree: false, ContainsPointers: true } type)
        {
            return;
        }

        IEnumerator<ulong>? references = ReferencesOf(obj, type);
        int next = 0;
        do
        {
            ReadOnlySpan<ulong> children = NextChildren(obj.Address, ref next, references);
            if (children.Length > 0)
            {
                visitor.Visit(children);
            }
        }
        while (next != Done);
    }

    // The next chunk of an object's references, without null references, references to itself (a multicast delegate
    // refers to itself, which does not make it shared) and the slots of static storage. The runtime stores static
    // fields in arrays held by handles; a reference from such a slot is the static field itself, which its own root
    // counts and follows. The span is a shared buffer, valid until the next call.
    private ReadOnlySpan<ulong> NextChildren(ulong address, ref int next, IEnumerator<ulong>? references)
    {
        ReadOnlySpan<ulong> all = NextReferences(address, ref next, references, out ulong firstSlot);
        bool storage = references is null && _staticStorage.Contains(address);
        int count = 0;
        for (int i = 0; i < all.Length; i++)
        {
            ulong child = all[i];
            if (child == 0 || child == address || (storage && Array.BinarySearch(_staticSlots, firstSlot + ((ulong)i * (ulong)_pointerSize)) >= 0))
            {
                continue;
            }

            // In place: the kept references are never ahead of the one read.
            _chunk[count++] = child;
        }

        return _chunk.AsSpan(0, count);
    }

    // Null for an array of references, whose elements ReadElements reads directly.
    private IEnumerator<ulong>? ReferencesOf(ClrObject obj, ClrType type) =>
        ShapeOf(type).ReferenceArray ? null : obj.EnumerateReferenceAddresses(carefully: true, considerDependantHandles: true).GetEnumerator();

    private bool IsObject(ulong address) => _heap.GetObjectType(address) is { IsFree: false };

    /// <summary>
    /// The next references of an object, at most a chunk: the elements of an array of references from element
    /// <paramref name="next"/>, or else the next ones <paramref name="references"/> yields. Moves
    /// <paramref name="next"/> on, to <see cref="Done"/> after the last. The span is a shared buffer, valid until the
    /// next call.
    /// </summary>
    private ReadOnlySpan<ulong> NextReferences(ulong address, ref int next, IEnumerator<ulong>? references, out ulong firstSlot)
    {
        if (references is null)
        {
            return ReadElements(_heap.GetObject(address), ref next, out firstSlot);
        }

        firstSlot = 0;
        int count = 0;
        while (count < ArrayChunk && references.MoveNext())
        {
            _chunk[count++] = references.Current;
        }

        if (count < ArrayChunk)
        {
            references.Dispose();
            next = Done;
        }

        return _chunk.AsSpan(0, count);
    }

    /// <summary>
    /// Reads the next elements of a single-dimension array of references, from element <paramref name="next"/>, and
    /// moves <paramref name="next"/> past them (to <see cref="Done"/> after the last one).
    /// </summary>
    private ReadOnlySpan<ulong> ReadElements(ClrObject array, ref int next, out ulong firstSlot)
    {
        // A corrupted length must not send the reads past the end of the array's segment.
        ulong data = array.Address + (ulong)(2 * _pointerSize);
        ulong segmentEnd = _heap.GetSegmentByAddress(array.Address)?.ObjectRange.End ?? data;
        ulong fits = segmentEnd > data ? (segmentEnd - data) / (ulong)_pointerSize : 0;
        int length = (int)Math.Min((ulong)Math.Max(array.AsArray().Length, 0), fits);
        int count = Math.Max(0, Math.Min(ArrayChunk, length - next));
        firstSlot = data + ((ulong)next * (ulong)_pointerSize);

        Span<ulong> values = _chunk.AsSpan(0, count);
        Span<byte> bytes = MemoryMarshal.AsBytes(values)[..(count * _pointerSize)];
        int read = _reader.Read(firstSlot, bytes) / _pointerSize;

        // A read can stop early at the end of a memory region, so the next one starts where this one stopped. The
        // elements after a part the dump lacks are not followed.
        next = read == 0 || next + read >= length ? Done : next + read;
        if (_pointerSize == sizeof(uint))
        {
            // Widen in place from the end, so no 4-byte value is overwritten before it is read.
            ReadOnlySpan<uint> narrow = MemoryMarshal.Cast<byte, uint>(bytes);
            for (int i = read - 1; i >= 0; i--)
            {
                values[i] = narrow[i];
            }
        }

        return values[..read];
    }

    /// <summary>
    /// Counts references from the registers and stack of every thread, and follows the objects only they reference.
    /// Reading precise stack roots can crash the DAC on some dumps, so each stack is scanned for words that hold the
    /// address of an object, from the thread's stack pointer up to the end of its stack (see <see cref="StackEnd"/>), or,
    /// where that is not known, up to the first page the dump lacks. A stale word can only make an object look shared or
    /// live, never owned by one referrer.
    /// </summary>
    private void AddStackRoots(ClrRuntime runtime, Stack<MarkFrame> pending)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * PageSize);
        byte[] context = new byte[ThreadRegisters.ContextSize];
        HashSet<uint>? osThreads = _reader is IThreadReader threadReader && threadReader.EnumerateOSThreadIds().ToHashSet() is { Count: > 0 } ids ? ids : null;
        CachedStackBounds? cachedBounds = RuntimeDataDescriptor.TryRead(_reader, runtime.ClrInfo.ContractDescriptorAddress) is { } descriptor &&
            descriptor.TryGetOffset("Thread", "CachedStackBase", out int baseOffset) &&
            descriptor.TryGetOffset("Thread", "CachedStackLimit", out int limitOffset)
            ? new CachedStackBounds(baseOffset, limitOffset)
            : null;
        HashSet<ulong> referenced = [];
        try
        {
            foreach (ClrThread thread in runtime.Threads)
            {
                if (!thread.IsAlive || thread.OSThreadId == 0)
                {
                    continue;
                }

                if (ThreadRegisters.Read(_reader, thread.OSThreadId, context) is not var (stackPointer, registers))
                {
                    // A thread the dump holds no OS thread for had exited, and its stack is gone with it.
                    if (osThreads?.Contains(thread.OSThreadId) == false)
                    {
                        ExitedThreads++;
                    }
                    else
                    {
                        _unscannedThreads.Add(thread);
                    }

                    continue;
                }

                string rootName = $"stack of thread {thread.ManagedThreadId}";
                referenced.Clear();
                foreach (ulong register in registers)
                {
                    AddStackWord(register, rootName, pending, referenced);
                }

                ulong address = stackPointer & ~(ulong)(_pointerSize - 1);
                ulong stackEnd = StackEnd(thread, cachedBounds, address);
                bool knownBase = stackEnd != 0;
                ulong end = knownBase ? stackEnd : address + Math.Min(MaxStackBytes, ulong.MaxValue - address);
                ulong scanned = 0;
                while (address < end)
                {
                    ThrowIfCancellationDue();
                    int wanted = (int)Math.Min((ulong)buffer.Length, end - address);
                    int read = _reader.Read(address, buffer.AsSpan(0, wanted)) / _pointerSize * _pointerSize;
                    if (read == 0)
                    {
                        if (!knownBase)
                        {
                            break;
                        }

                        address = (address & ~(ulong)(PageSize - 1)) + PageSize;
                        continue;
                    }

                    for (int offset = 0; offset < read; offset += _pointerSize)
                    {
                        ReadOnlySpan<byte> bytes = buffer.AsSpan(offset, _pointerSize);
                        AddStackWord(_pointerSize == sizeof(ulong) ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes), rootName, pending, referenced);
                    }

                    address += (ulong)read;
                    scanned += (ulong)read;
                }

                if (scanned == 0)
                {
                    _unscannedThreads.Add(thread);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Where the stack of <paramref name="thread"/> ends above <paramref name="stackPointer"/>; 0 when not known. A
    /// Windows dump records it in the thread's environment block. Other dumps do not, and memory past a thread's stack
    /// can be another mapping the kernel merged with it, such as a malloc arena that holds the finalization queue, so a
    /// scan to the first missing page would make every object such memory points to look live. The runtime publishes
    /// the bounds it cached for each thread from .NET 11 on; on x64 Linux the thread's control block ends the stack.
    /// </summary>
    private ulong StackEnd(ClrThread thread, CachedStackBounds? cachedBounds, ulong stackPointer)
    {
        if (IsStackEnd(thread.StackBase))
        {
            return thread.StackBase;
        }

        // A stack pointer outside the cached bounds is on another stack, such as the one a signal handler runs on.
        if (cachedBounds is { } bounds &&
            _reader.ReadPointer(thread.Address + (ulong)bounds.BaseOffset, out ulong cachedBase) && IsStackEnd(cachedBase) &&
            _reader.ReadPointer(thread.Address + (ulong)bounds.LimitOffset, out ulong cachedLimit) && cachedLimit <= stackPointer)
        {
            return cachedBase;
        }

        return _reader is { TargetPlatform: var platform, Architecture: Architecture.X64 } && platform == OSPlatform.Linux
            ? FindThreadControlBlock(_reader, stackPointer)
            : 0;

        bool IsStackEnd(ulong value) => value > stackPointer && value - stackPointer <= MaxStackBytes;
    }

    /// <summary>
    /// The address of the glibc thread control block that sits at the top of an x64 Linux thread's stack mapping, above
    /// <paramref name="stackPointer"/>: the first 64-byte aligned word past it that holds its own address and whose
    /// <c>self</c> field, two words on, holds it too. 0 when none is found before the first page the dump lacks, as for
    /// a process's main thread, whose control block is not on its stack, or under musl, whose block differs.
    /// </summary>
    internal static ulong FindThreadControlBlock(IMemoryReader memory, ulong stackPointer)
    {
        const int Alignment = 64;
        const int SelfOffset = 16;
        Span<byte> buffer = stackalloc byte[PageSize];
        ulong start = (stackPointer + Alignment) & ~(ulong)(Alignment - 1);
        for (ulong chunk = start; chunk - start < MaxStackBytes; chunk += (ulong)buffer.Length)
        {
            int read = memory.Read(chunk, buffer);
            for (int offset = 0; offset + SelfOffset + sizeof(ulong) <= read; offset += Alignment)
            {
                ulong candidate = chunk + (ulong)offset;
                if (BinaryPrimitives.ReadUInt64LittleEndian(buffer[offset..]) == candidate &&
                    BinaryPrimitives.ReadUInt64LittleEndian(buffer[(offset + SelfOffset)..]) == candidate)
                {
                    return candidate;
                }
            }

            if (read < buffer.Length)
            {
                return 0;
            }
        }

        return 0;
    }

    // referenced: the objects the thread's stack was already found to reference.
    private void AddStackWord(ulong word, string rootName, Stack<MarkFrame> pending, HashSet<ulong> referenced)
    {
        if (_marks.IsReached(word))
        {
            _marks.AddReferrer(word);
        }
        else if (word % (ulong)_pointerSize == 0 && _marks.InHeap(word) && IsObject(word) && !_heap.IsObjectCorrupted(word, out _))
        {
            Mark(new HeapRoot(RootKind.Stack, rootName, word), pending);
        }
        else
        {
            return;
        }

        if (referenced.Add(word))
        {
            _rootReferences.Add(new HeapRoot(RootKind.Stack, rootName, word));
        }
    }

    private void Record(ClrObject obj, ulong size, ClrType type, HeapRoot root, ulong referrer)
    {
        if (size >= MinLargeObjectBytes && _heap.GetSegmentByAddress(obj.Address) is { Kind: GCSegmentKind.Large })
        {
            _largeObjectOwners.Add(obj.Address, root);
        }

        Shape shape = ShapeOf(type);
        if (shape.Delegate is { } layout)
        {
            long invocations = ClrDelegates.InvocationCount(obj, layout);
            if (invocations >= MinContainerItems)
            {
                _delegates.Add(new HeapDelegate(obj.Address, layout, invocations, root, referrer));
            }
        }
        else if (shape.Collection is { } collection && ClrCollections.ReadHistory(obj, collection) is { Count: >= MinContainerItems } history)
        {
            _collections.Add(new HeapCollection(obj.Address, collection, history, root, referrer));
        }
    }

    private Shape ShapeOf(ClrType type)
    {
        if (ReferenceEquals(type, _lastType))
        {
            return _lastShape;
        }

        if (!_shapes.TryGetValue(type.MethodTable, out Shape shape))
        {
            bool referenceArray = type is { IsArray: true, ElementType: ClrElementType.SZArray, ComponentType.IsObjectReference: true };
            shape = new Shape(ClrDelegates.Layout(type), ClrCollections.Layout(type), referenceArray);
            _shapes.Add(type.MethodTable, shape);
            if (_threadStatics is { } threadStatics && type.Module is { } module
                && threadStatics.Definitions.Contains((module.Address, type.MetadataToken)) && !threadStatics.Types.Contains(type.MethodTable))
            {
                _instantiations.Add(type);
            }
        }

        _lastType = type;
        _lastShape = shape;
        return shape;
    }

    private bool HoldsStaticSlot(ClrObject array)
    {
        int index = Array.BinarySearch(_staticSlots, array.Address);
        int next = index >= 0 ? index : ~index;
        return next < _staticSlots.Length && _staticSlots[next] < array.Address + array.Size;
    }

    private void ThrowIfCancellationDue()
    {
        if (++_steps % CancellationInterval == 0)
        {
            _cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private readonly record struct Shape(DelegateLayout? Delegate, CollectionLayout? Collection, bool ReferenceArray);

    /// <summary>The types a module lists that have thread-static reference fields, by method table and by definition.</summary>
    private sealed record ThreadStaticDefinitions(HashSet<ulong> Types, HashSet<(ulong Module, int Token)> Definitions);

    /// <summary>Offsets of the stack base and limit the runtime caches in its native thread object.</summary>
    private readonly record struct CachedStackBounds(int BaseOffset, int LimitOffset);

    // Next is Unvisited before the object is counted, Done after its last reference, and otherwise the next element
    // of an array of references, or 0 while References has more to yield. OwnedFrame uses the same encoding.
    private readonly record struct MarkFrame(ulong Address, ulong Referrer, int Next, IEnumerator<ulong>? References = null);

    private record struct OwnedFrame(ulong Address, int Parent)
    {
        public int Next = Unvisited;

        public IEnumerator<ulong>? References;

        public long Bytes;
    }
}

/// <summary>Receives the references of an object from <see cref="HeapGraph.VisitChildren{TVisitor}"/>.</summary>
internal interface IChildVisitor
{
    /// <summary>The next references; the span is valid only during the call.</summary>
    void Visit(scoped ReadOnlySpan<ulong> children);
}

/// <summary>A GC root the heap was followed from. <c>Name</c> is <c>Namespace.Type.Field</c> for a static or thread-static field.</summary>
internal sealed record HeapRoot(RootKind Kind, string Name, ulong Object)
{
    /// <summary>Whether the root is a static or thread-static field, whose name is the field's ID.</summary>
    public bool IsField => Kind is RootKind.StaticField or RootKind.ThreadStatic;
}

/// <summary>
/// A multicast delegate with many targets, such as the backing field of a busy event. <c>Root</c> and
/// <c>Referrer</c> are where it was first reached from; <c>Referrer</c> is 0 when the root references it.
/// </summary>
internal readonly record struct HeapDelegate(ulong Address, DelegateLayout Layout, long Invocations, HeapRoot Root, ulong Referrer);

/// <summary>
/// A recognized collection with many items. <c>Root</c> and <c>Referrer</c> are where it was first reached from;
/// <c>Referrer</c> is 0 when the root references it.
/// </summary>
internal readonly record struct HeapCollection(ulong Address, CollectionLayout Layout, CollectionHistory History, HeapRoot Root, ulong Referrer);

/// <summary>The live objects of one type.</summary>
internal readonly record struct TypeTally(ClrType Type, long Count, long Bytes);

/// <summary>What an object keeps alive by itself.</summary>
/// <param name="Bytes">Size of the object and of everything only it keeps alive.</param>
/// <param name="DominantType">The type with the most bytes among them.</param>
internal readonly record struct HeapRetention(long Bytes, ClrType? DominantType);
