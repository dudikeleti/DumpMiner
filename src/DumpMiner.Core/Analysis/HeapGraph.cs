// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Native;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Analysis;

/// <summary>
/// The live objects of the managed heap, found once per analysis and shared by every heap rule. Objects are followed
/// from static and thread-static fields, strong GC handles and the finalization queue, then from every register and
/// stack word that holds the address of an object, of each thread that can hold references (see
/// <see cref="HoldsNoReferences"/>). For each live object it records whether more than one reference points to it,
/// which proves what a single owner keeps alive. Not thread-safe: queries fill caches.
/// </summary>
internal sealed class HeapGraph
{
    /// <summary>Collections with fewer items are not recorded.</summary>
    internal const int MinContainerItems = 16;

    // The event of many objects can have few subscribers on each, and many on all together.
    private const int MinTargets = 2;

    internal const string UnknownType = "(unknown type)";

    /// <summary>The name of a thread-static root whose field the dump does not tell.</summary>
    internal const string UnknownThreadStaticField = "(unknown type).(unknown field)";

    private const int CancellationInterval = 4096;
    private const int MaxPathSearch = 1_000_000;
    internal const ulong MaxStackBytes = 64 * 1024 * 1024;
    private const int PageSize = 4096;

    // The smallest object of a program on the large object heap: an array of 1,000 doubles on 32-bit .NET Framework.
    // The runtime's own smaller arrays there hold static fields and get no owner.
    private const ulong MinLargeObjectBytes = 8000;

    // Finding the segment of every object would take long, and a smaller size that is wrong changes no result much.
    private const ulong MinCheckedBytes = 85_000;

    // How far into the runtime's native thread object to look for its thread-local data and cached stack bounds, where
    // no descriptor says.
    private const int MaxThreadObjectScan = 2048;

    // References are followed this many at a time, so a huge array never floods the work stack.
    private const int ArrayChunk = 4096;

    // Retained keeps the size of every subtree at least this large, so the sizes inside a walked subtree are free.
    private const long MinCachedSubtree = 1024 * 1024;
    private const int MaxCachedSubtrees = 1_000_000;

    private const int Unvisited = -1;
    private const int Done = int.MaxValue;

    // The runtime frame at the base of the stack of every thread the runtime starts to run managed code, such as the
    // finalizer thread. It reports no references.
    private const string ThreadStartFrame = "DebuggerU2MCatchHandlerFrame";

    // The runtime frame of a method that called native code. It reports no references: the method's own frame does.
    internal const string NativeCallFrame = "InlinedCallFrame";

    /// <summary>How the names of the frames start that the runtime's own code leaves where compiled code called it; none from .NET 10 on.</summary>
    internal const string HelperFrame = "HelperMethodFrame";

    // More than native code of the runtime ever protects for a thread, or in one place: a longer chain is damaged.
    private const int MaxProtectingFrames = 1024;

    // Enough for the fields and the collections of what a method works with, and little next to a walk of the heap, also when
    // there are hundreds of threads.
    private const int MaxLeads = 1000;

    // Enough to tell whether something refers into a lost part of the heap.
    private const int MaxBrokenReferences = 100_000;

    private readonly ClrHeap _heap;
    private readonly IDataReader _reader;
    private readonly int _pointerSize;
    private readonly ObjectMarks _marks;
    private readonly ulong[] _staticSlots;
    private readonly HashSet<ulong> _dependentKeys;
    private readonly IReadOnlyList<ClrType> _ofGenericTypes;
    private readonly ulong[] _chunk = new ulong[ArrayChunk];
    private readonly List<HeapRoot> _roots = [];
    private readonly List<HeapRoot> _rootReferences = [];

    // The objects that a variable of Main was found to hold, until the scan of its stack comes to them.
    private readonly HashSet<ulong> _variablesOfMain = [];

    // The words of the stacks that hold the address of an object though the runtime knows of no such reference there.
    private readonly List<(ulong Word, string RootName, bool OfMain)> _leftOnStacks = [];
    private readonly List<HeapDelegate> _delegates = [];
    private readonly List<HeapCollection> _collections = [];
    private readonly HashSet<ulong> _staticStorage = [];
    private readonly HashSet<ulong> _threadStaticSlots = [];

    // The arrays that keep the threads' thread-static values, and the most of them a thread has. Each value is a root of
    // its own, named by its field, so a stale address of an array on a stack must not make the stack the root of them all.
    private readonly HashSet<ulong> _threadStorage = [];
    private readonly int _longestThreadStorage;
    private readonly List<ClrThread> _unscannedThreads = [];
    private int _lostThreads;
    private readonly Dictionary<string, ClrThread> _stackThreads = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, Shape> _shapes = [];
    private readonly List<ClrType> _instantiations = [];
    private readonly Dictionary<ulong, HeapRetention> _retained = [];
    private readonly Dictionary<ulong, long> _subtreeBytes = [];
    private readonly Dictionary<ulong, HeapRoot> _largeObjectOwners = [];
    private readonly Dictionary<ulong, TypeTally>? _census;
    private readonly Func<ClrType, bool>? _collect;
    private readonly ulong _collectMinSize;
    private readonly Dictionary<ulong, bool>? _collectedTypes;
    private readonly CollectedObject? _collected;
    private readonly HashSet<ulong> _walkedSegments = [];
    private readonly List<ulong> _broken = [];
    private HeapDamage? _damage;
    private bool _soughtDamage;
    private CancellationToken _cancellationToken;
    private readonly ThreadStaticDefinitions? _threadStatics;
    private ClrType? _lastType;
    private Shape _lastShape;
    private ClrType? _lastCollectedType;
    private bool _lastCollects;

    // The objects a walk of each segment in _walkedSegments found; needed only while the graph is built.
    private ObjectMarks? _objectStarts;
    private long _steps;
    private int _rootedInstantiations;

    /// <param name="runtime">The runtime whose heap to follow.</param>
    /// <param name="cancellationToken">Cancels the walk and, until <see cref="CancelQueriesWith"/>, later queries.</param>
    /// <param name="takeCensus">Whether to count the live objects of each type, for <see cref="Census"/>.</param>
    /// <param name="collect">Which types' live objects to hand to <paramref name="collected"/>; null for none.</param>
    /// <param name="collectMinSize">The size from which <paramref name="collect"/> picks an object, in bytes.</param>
    /// <param name="collected">
    /// Receives each live object <paramref name="collect"/> picks, as the graph first reaches it; needed with it.
    /// </param>
    /// <param name="session">
    /// The open dump, which tells what the frames of a stack hold where the runtime cannot (see <see cref="FrameReferences"/>);
    /// null to take each word of a stack for a reference.
    /// </param>
    internal HeapGraph(
        ClrRuntime runtime, CancellationToken cancellationToken, bool takeCensus = false, Func<ClrType, bool>? collect = null, ulong collectMinSize = 0, CollectedObject? collected = null,
        DumpSession? session = null)
    {
        if ((collect is null) != (collected is null))
        {
            throw new ArgumentException("A heap graph that collects objects needs both what to collect and where to hand them.", nameof(collected));
        }

        _collectMinSize = collectMinSize;
        _heap = runtime.Heap;
        _census = takeCensus ? [] : null;
        _collect = collect;
        (_collectedTypes, _collected) = collect is null ? (null, null) : (new Dictionary<ulong, bool>(), collected);
        _reader = runtime.DataTarget.DataReader;
        _pointerSize = _reader.PointerSize;
        _cancellationToken = cancellationToken;
        _marks = new ObjectMarks(_heap.Segments.Select(static s => s.ObjectRange), _pointerSize);
        _dependentKeys = [.. runtime.EnumerateHandles().Where(static h => h.HandleKind == ClrHandleKind.Dependent).Select(static h => h.Object.Address)];

        _threadStatics = new ThreadStaticDefinitions([], [], []);
        _ofGenericTypes = GenericStatics.Types(runtime, cancellationToken);
        List<StaticRoot> statics = [.. StaticRoots(runtime, _threadStatics, _ofGenericTypes, cancellationToken)];
        _staticSlots = [.. statics.Select(static s => s.Slot).Order()];
        _threadStaticSlots.UnionWith(statics.Where(static s => s.Root.Kind == RootKind.ThreadStatic).Select(static s => s.Slot));
        Stack<MarkFrame> pending = new();
        foreach (HeapRoot root in statics.Where(static s => s.LoaderAllocator == 0).Select(static s => s.Root).Concat(HandleRoots(runtime)).Concat(FinalizerRoots(_heap)))
        {
            _rootReferences.Add(root);
            Mark(root, pending);
        }

        ClrThread[] threads = [.. runtime.Threads.Where(static t => t.IsAlive)];
        List<ThreadStorage> storage = [.. FindThreadStorage(runtime, threads)];
        _threadStorage.UnionWith(storage.SelectMany(static s => s.Containers.Select(static c => c.Address).Prepend(s.Array.Address)));
        _longestThreadStorage = storage.Select(static s => s.Array.Length).DefaultIfEmpty().Max();
        AddStackRoots(runtime, session, pending);
        List<IGrouping<ulong, StaticRoot>> collectible = [.. statics.Where(static s => s.LoaderAllocator != 0).GroupBy(static s => s.LoaderAllocator)];
        AddCollectibleStaticRoots(collectible, pending);
        AddInstantiationThreadStaticRoots(threads, pending);
        AddThreadStorageRoots(threads, storage, pending);
        AddCollectibleStaticRoots(collectible, pending);
        AddLeftOnStacks(pending);
        AddCollectibleStaticRoots(collectible, pending);
        _threadStatics = null;
        _objectStarts = null;
        _walkedSegments.Clear();
        _variablesOfMain.Clear();
    }

    /// <summary>Bytes of the live objects.</summary>
    public long LiveBytes { get; private set; }

    /// <summary>
    /// Makes later queries check <paramref name="cancellationToken"/> instead of the token the graph was built with: an
    /// engine keeps the graph of an open dump and queries it for each request.
    /// </summary>
    internal void CancelQueriesWith(CancellationToken cancellationToken) => _cancellationToken = cancellationToken;

    /// <summary>Number of live objects.</summary>
    internal long LiveObjects { get; private set; }

    /// <summary>
    /// Addresses that live objects refer to although no object starts there, the first <see cref="MaxBrokenReferences"/> of
    /// them. An intact heap has none.
    /// </summary>
    internal IReadOnlyList<ulong> BrokenReferences => _broken;

    /// <summary>
    /// What a damaged dump lost of the heap; null when nothing was. The marks alone cannot tell: where an array is lost with
    /// what it holds, nothing refers to the lost objects any more. So the first use walks every segment.
    /// </summary>
    internal HeapDamage? Damage
    {
        get
        {
            if (!_soughtDamage)
            {
                _damage = HeapDamage.Of(_heap, HeapInstances.KeepingNone(_heap, _cancellationToken), LostStacks, () => this);
                _soughtDamage = true;
            }

            return _damage;
        }
    }

    /// <summary>Why the live objects are too few; null when a damaged dump lost nothing of the heap.</summary>
    internal OutcomeReason? Shortfall => Damage is null ? null : OutcomeReason.DumpDamaged;

    /// <summary>The number and bytes of the live objects of each type; null unless the graph was built to take a census.</summary>
    internal IEnumerable<TypeTally>? Census => _census?.Values;

    /// <summary>
    /// <see cref="Census"/> by full type name: types of the same name, such as one per application domain or load
    /// context, add up, and types without a name count as <see cref="UnknownType"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The graph was not built to take a census.</exception>
    internal Dictionary<string, TypeTotal> CensusByName()
    {
        Dictionary<string, TypeTotal> types = new(StringComparer.Ordinal);
        foreach (TypeTally tally in Census ?? throw new InvalidOperationException("The graph was not built to take a census."))
        {
            ref TypeTotal total = ref CollectionsMarshal.GetValueRefOrAddDefault(types, tally.Type.DisplayName ?? UnknownType, out _);
            total = new(total.Count + tally.Count, total.Bytes + tally.Bytes);
        }

        return types;
    }

    /// <summary>
    /// Live threads whose registers or stack (see <see cref="LostStacks"/>) the dump does not hold, or that run on another stack than their own from
    /// where the way back to it was not found. Their references are not all counted: an object only they hold is missed,
    /// and an object they share can look owned by its other referrer.
    /// </summary>
    internal IReadOnlyList<ClrThread> UnscannedThreads => _unscannedThreads;

    /// <summary>How many threads' references are not all counted: <see cref="UnscannedThreads"/>, and the managed threads that a damaged dump does not list.</summary>
    internal int UnscannedStacks => _unscannedThreads.Count + _lostThreads;

    /// <summary>How many of <see cref="UnscannedStacks"/> a damaged dump lost, as <see cref="HeapDamage.StacksLost"/> counts them.</summary>
    internal int LostStacks => _unscannedThreads.Count(ThreadWalk.IsLost) + _lostThreads;

    /// <summary>The thread of each stack root scanned, by the root's name.</summary>
    internal IReadOnlyDictionary<string, ClrThread> StackThreads => _stackThreads;

    /// <summary>Threads the runtime still lists as live that had exited when the dump was written.</summary>
    internal int ExitedThreads { get; private set; }

    /// <summary>
    /// The roots objects were first reached from, in order: static fields, thread-static fields, strong GC handles, the
    /// finalization queue, thread stacks, the thread-static fields of generic types' instantiations, the other values
    /// threads keep for thread-static fields, then the words on thread stacks that the runtime takes for no reference.
    /// Each live object belongs to the first root that reached it.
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

    /// <summary>Live multicast delegates with at least <see cref="MinTargets"/> targets.</summary>
    internal IReadOnlyList<HeapDelegate> MulticastDelegates => _delegates;

    /// <summary>Live recognized collections with at least <see cref="MinContainerItems"/> items.</summary>
    internal IReadOnlyList<HeapCollection> Collections => _collections;

    /// <summary>
    /// True when exactly one reference to the object exists: from one field or array element of a live object, from a
    /// dependent handle whose key is live, from one static field, GC handle or stack word, or from the finalization
    /// queue.
    /// </summary>
    internal bool HasSingleReferrer(ulong address) => _marks.IsSingle(address);

    /// <summary>True when the object is live: a root references it, directly or through other live objects.</summary>
    internal bool IsLive(ulong address) => _marks.IsReached(address);

    /// <summary>The name of the type of the object at <paramref name="address"/>, or <see cref="UnknownType"/>.</summary>
    internal string TypeOf(ulong address) => _heap.GetObjectType(address)?.DisplayName ?? UnknownType;

    /// <summary>The root through which the marking first reached a live object of the large object heap; null for any other object.</summary>
    internal HeapRoot? LargeObjectOwner(ulong address) => _largeObjectOwners.GetValueOrDefault(address);

    /// <summary>An array, a multicast delegate or a recognized collection: an object that holds many others.</summary>
    internal bool IsContainer(ClrType type) => type.IsArray || ShapeOf(type) is { Delegate: not null } or { Collection: not null };

    /// <summary>The name of the root that stands for the stack and registers of a thread.</summary>
    internal static string StackRootName(int managedThreadId) => string.Create(CultureInfo.InvariantCulture, $"stack of thread {managedThreadId}");

    /// <summary>An array in which the runtime stores static fields; its references are the static fields themselves.</summary>
    internal bool IsStaticStorage(ulong address) => _staticStorage.Contains(address);

    /// <summary>
    /// Whether a root is the handle to an array in which the runtime stores static fields. The fields that the dump names
    /// are roots of their own, so what hangs from the array is what the others hold. Where the dump names none, only the
    /// runtime makes such an array: on the heap for pinned objects, or, before there was one, with a pinned handle, which
    /// .NET refuses a program for an array of objects.
    /// </summary>
    internal bool IsStaticStorage(GraphRoot root) =>
        root.Kind == RootKind.Handle
        && (IsStaticStorage(root.Object)
            || (ObjectArray(root.Object) is not null
                && (_heap.GetSegmentByAddress(root.Object)?.Kind == GCSegmentKind.Pinned || root.Name.StartsWith(HandleName(ClrHandleKind.Pinned), StringComparison.Ordinal))));

    /// <summary>
    /// The object at an address. One without a type where the dump shows none: also where its number of elements was overwritten and
    /// it would end behind its segment, as what it takes and refers to is not known then.
    /// </summary>
    internal ClrObject GetObject(ulong address)
    {
        ClrObject obj = _heap.GetObject(address);
        bool isCut = obj.Type is { IsArray: true } or { IsString: true } && obj.Size >= MinCheckedBytes
            && _heap.GetSegmentByAddress(address) is { } segment && !ObjectReader.FitsIn(segment, obj);
        return isCut ? default : obj;
    }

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
                ClrObject obj = GetObject(frame.Address);
                if (obj.Type is not { IsFree: false } type)
                {
                    stack[index] = frame with { Next = Done };
                    continue;
                }

                long size = (long)obj.Size;
                CollectionsMarshal.GetValueRefOrAddDefault(bytesByType, type, out _) += size;
                frame.Bytes = size;
                if (!HasReferences(obj, type))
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
            if (obj.Type is not { } type || !HasReferences(obj, type))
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
    internal IReadOnlyList<ulong>? FindPath(ulong from, ulong to) => FindPath(from, new HashSet<ulong> { to });

    /// <summary>
    /// A shortest chain of references from <paramref name="from"/> to the nearest of <paramref name="to"/>, both ends
    /// included; null when none is found among the first million objects searched.
    /// </summary>
    internal IReadOnlyList<ulong>? FindPath(ulong from, IReadOnlySet<ulong> to)
    {
        Dictionary<ulong, ulong> referrers = new() { [from] = 0 };
        Queue<ulong> pending = new([from]);
        ulong found = to.Contains(from) ? from : 0;
        while (found == 0 && pending.TryDequeue(out ulong current))
        {
            ClrObject obj = _heap.GetObject(current);
            if (obj.Type is not { } type || !HasReferences(obj, type))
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
                    if (to.Contains(child))
                    {
                        found = child;
                        break;
                    }

                    pending.Enqueue(child);
                }
            }
        }

        if (found == 0)
        {
            return null;
        }

        List<ulong> path = [];
        for (ulong step = found; step != 0; step = referrers[step])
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
        FieldTo(referrer, target) is { ContainingType.DisplayName: { } type } field ? $"{type}.{FieldName(field)}" : null;

    /// <summary>Describes a chain of references from a root, naming the field behind each step.</summary>
    internal ObjectPathEvidence DescribePath(HeapRoot root, IReadOnlyList<ulong> path, string title)
    {
        List<PathStep> steps = new(path.Count);
        for (int i = 0; i < path.Count; i++)
        {
            steps.Add(new PathStep
            {
                Address = Hex.Address(path[i]),
                Type = _heap.GetObjectType(path[i])?.DisplayName ?? UnknownType,
                Field = i == 0 ? null : FieldTo(path[i - 1], path[i]) is { } field ? FieldName(field) : null,
            });
        }

        var pathRoot = new PathRoot { Kind = root.Kind, Name = root.Name };
        return new ObjectPathEvidence { Title = title, Root = pathRoot, Steps = steps, Signature = OwnerSignature.Compute(pathRoot, steps) };
    }

    /// <summary>
    /// A field that the compiler made for something the source names has that name: the property of a backing field, and
    /// the parameter of a primary constructor that the type's members use, <c>&lt;name&gt;P</c>.
    /// </summary>
    internal static string FieldName(string name) => PropertyOf(name) ?? name switch
    {
        ['<', .. { Length: > 0 } parameter, '>', 'P'] when !parameter.Contains('>') => parameter,
        _ => name,
    };

    /// <summary>
    /// The property that a field keeps the value of: <c>&lt;Name&gt;k__BackingField</c> as the C# compiler writes it,
    /// <c>Name@</c> as F#'s does. Null for a field that the source declares.
    /// </summary>
    internal static string? PropertyOf(string field) => field switch
    {
        ['<', .. var rest] when rest.IndexOf(">k__BackingField", StringComparison.Ordinal) is var end and > 0 => rest[..end],
        [.. { Length: > 0 } property, '@'] => property,
        _ => null,
    };

    /// <summary>The names in metadata of a field that <see cref="FieldName(string)"/> gives this name.</summary>
    internal static string[] StoredFieldNames(string name) => [name, $"<{name}>k__BackingField", $"<{name}>P", $"{name}@"];

    /// <summary>A field's name, or its metadata token when neither the dump nor this machine has the metadata that names it.</summary>
    internal static string FieldName(ClrField field) => field.Name is { } name ? FieldName(name) : $"0x{field.Token:x8}";

    // Static fields, those of the types made of generic ones last, then [ThreadStatic] fields. ClrMD lists no root for the value a thread holds in a [ThreadStatic]
    // field, which keeps it alive while the thread runs, so each such value is a root of its own. A module lists one
    // type per definition, so the thread-static fields of a generic type are only recorded here, for its instantiations.
    private static IEnumerable<StaticRoot> StaticRoots(ClrRuntime runtime, ThreadStaticDefinitions threadStatics, IReadOnlyList<ClrType> ofGenericTypes, CancellationToken cancellationToken)
    {
        List<(string Name, ClrThreadStaticField Field, ulong LoaderAllocator)> threadStaticFields = [];
        bool firstDomain = true;

        // From .NET 9 on the boxes of structs are found in the arrays that a thread keeps its values in.
        bool withBoxes = StaticStorage.Of(runtime).IsByModule;
        foreach (ClrAppDomain domain in runtime.AppDomains)
        {
            foreach (ClrModule module in runtime.EnumerateModules())
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (ClrType type in TypesWithStaticFields(module))
                {
                    ulong loaderAllocator = type.IsCollectible ? LoaderAllocatorOf(type) : 0;
                    foreach (StaticRoot root in Values(domain, type, loaderAllocator))
                    {
                        yield return root;
                    }

                    if (firstDomain && type.ThreadStaticFields.Any(StaticStorage.HoldsObject))
                    {
                        threadStatics.Types.Add(type.MethodTable);
                        threadStatics.Definitions.Add((module.Address, type.MetadataToken));
                        threadStaticFields.AddRange(type.ThreadStaticFields.Where(f => f.IsObjectReference || (withBoxes && StaticStorage.HoldsObject(f))).Select(f => (QualifiedName(type, f), f, loaderAllocator)));
                        threadStatics.Structs.AddRange(StructFields(type));
                    }
                }
            }

            foreach (StaticRoot root in ofGenericTypes.SelectMany(t => Values(domain, t, t.IsCollectible ? LoaderAllocatorOf(t) : 0)))
            {
                yield return root;
            }

            firstDomain = false;
        }

        foreach (ClrThread thread in runtime.Threads.Where(static t => t.IsAlive))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach ((string name, ClrThreadStaticField field, ulong loaderAllocator) in threadStaticFields)
            {
                if (field.ObjectOn(thread) is { IsValid: true } value)
                {
                    yield return new StaticRoot(new HeapRoot(RootKind.ThreadStatic, name, value.Address), field.GetAddress(thread), loaderAllocator);
                }
            }
        }

        static IEnumerable<StaticRoot> Values(ClrAppDomain domain, ClrType type, ulong loaderAllocator)
        {
            foreach (ClrStaticField field in type.StaticFields)
            {
                if (field.IsObjectReference && field.ObjectIn(domain) is { IsValid: true } value)
                {
                    yield return new StaticRoot(new HeapRoot(RootKind.StaticField, QualifiedName(type, field), value.Address), field.GetAddress(domain), loaderAllocator);
                }
            }
        }
    }

    /// <summary>
    /// The object that stands for all the types of an assembly that can be unloaded: its load context goes once nothing holds
    /// it, and each object of such a type does. 0 for a type that stays until the process ends, and when the dump lacks it.
    /// </summary>
    internal static ulong LoaderAllocatorOf(ClrType type) =>
        type.IsCollectible && type.LoaderAllocatorHandle is var handle and not 0 ? type.Heap.Runtime.DataTarget.DataReader.ReadPointer(handle) : 0;

    // The fields of a type that can be unloaded, thread-static ones too, keep their objects alive only as long as something else keeps its
    // loader allocator: the garbage collector follows them from there. What one of them holds can keep another's.
    private void AddCollectibleStaticRoots(List<IGrouping<ulong, StaticRoot>> statics, Stack<MarkFrame> pending)
    {
        while (statics.FindAll(s => IsLive(s.Key)) is { Count: > 0 } reached)
        {
            statics.RemoveAll(s => IsLive(s.Key));
            foreach (StaticRoot root in reached.SelectMany(static s => s))
            {
                _rootReferences.Add(root.Root);
                Mark(root.Root, pending);
            }
        }
    }

    // ClrMD reads a type's fields from its module's metadata as it lists the types, and fails on damaged metadata with
    // whatever exception the bad bytes lead to, such as a NullReferenceException in ClrType.CacheFields. Leaving the
    // module out would make the objects its static fields hold look dead, so the walk fails as a damaged dump does.
    internal static ClrType[] TypesWithStaticFields(ClrModule module)
    {
        try
        {
            ClrType[] types = [.. module.EnumerateTypesWithStaticFields()];
            foreach (ClrType type in types)
            {
                // Read with the static fields, from the same metadata.
                _ = type.ThreadStaticFields.Length;
            }

            return types;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidDataException($"The metadata of {Path.GetFileName(module.Name)} in the dump is damaged: the static fields of its types cannot be read, so the objects they keep alive are unknown ({ex.GetType().Name}).", ex);
        }
    }

    // The instantiations of generic types with thread-static fields are found among the types of the live objects, so
    // their values are roots after all the others. A thread keeps its values in an array on the heap. Before .NET 9 a GC
    // handle holds that array, so marking has followed the slot already. From .NET 9 on no root the dump lists reaches
    // it, so the slot is a root of its own, also of a value something else reached. Called again for the instantiations
    // that later marking meets.
    private void AddInstantiationThreadStaticRoots(ClrThread[] threads, Stack<MarkFrame> pending)
    {
        for (; _rootedInstantiations < _instantiations.Count; _rootedInstantiations++)
        {
            ClrType type = _instantiations[_rootedInstantiations];
            _threadStatics!.Structs.AddRange(StructFields(type));
            foreach (ClrThreadStaticField field in type.ThreadStaticFields.Where(static f => f.IsObjectReference))
            {
                foreach (ClrThread thread in threads)
                {
                    ThrowIfCancellationDue();
                    if (field.ObjectOn(thread) is { IsValid: true } value && field.GetAddress(thread) is var slot &&
                        !_threadStaticSlots.Contains(slot) && !InReachedObject(slot))
                    {
                        AddThreadStaticRoot(new HeapRoot(RootKind.ThreadStatic, QualifiedName(type, field), value.Address), slot, pending);
                    }
                }
            }
        }
    }

    // From .NET 9 on a thread keeps the values of each type's thread-static fields in an array, and those arrays in one
    // more that the runtime reports to the GC for the thread. Its values that no field above roots are found only there:
    // the box of a struct, or the value of a generic type's instantiation with no live object. A value is named by its
    // field where a struct field or the value's own type tells it, as for a pooled async state machine box. The values
    // with a name go first, since marking them can show instantiations whose fields name others.
    private void AddThreadStorageRoots(ClrThread[] threads, List<ThreadStorage> storage, Stack<MarkFrame> pending)
    {
        if (storage.Count == 0)
        {
            return;
        }

        List<StoredValue> unnamed = [.. StoredValues(storage)];
        int rooted;
        do
        {
            AddInstantiationThreadStaticRoots(threads, pending);
            List<StoredValue> left = [];
            foreach (StoredValue value in unnamed.Where(v => !_threadStaticSlots.Contains(v.Slot)))
            {
                if (ThreadStaticName(value) is { } name)
                {
                    AddThreadStaticRoot(new HeapRoot(RootKind.ThreadStatic, name, value.Value.Address), value.Slot, pending);
                }
                else
                {
                    left.Add(value);
                }
            }

            rooted = unnamed.Count - left.Count;
            unnamed = left;
        }
        while (rooted > 0 && unnamed.Count > 0);

        foreach (StoredValue value in unnamed)
        {
            AddThreadStaticRoot(new HeapRoot(RootKind.ThreadStatic, UnknownThreadStaticField, value.Value.Address), value.Slot, pending);
        }

        AddInstantiationThreadStaticRoots(threads, pending);
    }

    private IEnumerable<ThreadStorage> FindThreadStorage(ClrRuntime runtime, ClrThread[] threads)
    {
        if (FindThreadStorageLayout(runtime, threads) is not { } layout)
        {
            yield break;
        }

        foreach (ClrThread thread in threads)
        {
            if (_reader.ReadPointer(thread.Address + (ulong)layout.DataOffset, out ulong data) && data != 0 &&
                _reader.ReadPointer(data + (ulong)layout.ArrayOffset, out ulong address) && ObjectArray(address) is { } array)
            {
                yield return new ThreadStorage(thread, array, [.. Enumerable.Range(0, array.Length).Select(i => ObjectArray(array.GetObjectValue(i).Address)).OfType<ClrArray>()]);
            }
        }
    }

    // Also true for an array that a thread outgrew: it still points to the arrays with the thread's values.
    private bool IsThreadStorage(ulong address) =>
        _threadStorage.Contains(address) ||
        (_longestThreadStorage > 0 && ObjectArray(address) is { } array && array.Length < _longestThreadStorage &&
            Enumerable.Range(0, array.Length).Any(i => _threadStorage.Contains(array.GetObjectValue(i).Address)));

    // The values in the threads' storage whose slots no root and no reached object holds.
    private IEnumerable<StoredValue> StoredValues(List<ThreadStorage> storage)
    {
        foreach ((ClrThread thread, _, ClrArray[] containers) in storage)
        {
            foreach (ClrArray values in containers.Where(c => !_marks.IsReached(c.Address)))
            {
                for (int i = 0; i < values.Length; i++)
                {
                    ThrowIfCancellationDue();
                    ulong slot = values.Address + (ulong)((2 + i) * _pointerSize);
                    if (values.GetObjectValue(i) is { IsValid: true } value && !_threadStaticSlots.Contains(slot))
                    {
                        yield return new StoredValue(thread, slot, value);
                    }
                }
            }
        }
    }

    private void AddThreadStaticRoot(HeapRoot root, ulong slot, Stack<MarkFrame> pending)
    {
        _threadStaticSlots.Add(slot);
        _rootReferences.Add(root);
        Mark(root, pending);
    }

    // The field of a struct, or of the value's own type, whose slot holds the value on its thread.
    private string? ThreadStaticName(StoredValue stored)
    {
        (ClrThread thread, ulong slot, ClrObject value) = stored;
        foreach ((string name, ClrThreadStaticField field) in _threadStatics!.Structs)
        {
            if (field.AddressOn(thread) == slot)
            {
                return name;
            }
        }

        return value.Type is { } type && type.ThreadStaticFields.FirstOrDefault(f => f.AddressOn(thread) == slot) is { } own
            ? QualifiedName(type, own)
            : null;
    }

    // Where a thread's storage array is: the runtime's thread points to its thread-local data, which points to the array.
    // .NET 11 describes both in its data descriptor. .NET 9 and 10 do not; their thread-local data holds two 32-bit counts,
    // the array, the collectible types' array, then the thread, so the first offset is the only one in the native thread
    // object that leads back to the thread on every live thread that has data there, at least half of them. ClrMD reads
    // the version of a Linux runtime as 0.0, so that is no reason to skip it.
    private ThreadStorageLayout? FindThreadStorageLayout(ClrRuntime runtime, ClrThread[] threads)
    {
        if (runtime.ClrInfo is not { Flavor: ClrFlavor.Core, Version.Major: 0 or >= 9 })
        {
            return null;
        }

        if (RuntimeDataDescriptor.TryRead(_reader, runtime.ClrInfo.ContractDescriptorAddress) is { } descriptor)
        {
            return descriptor.TryGetOffset("Thread", "ThreadLocalDataPtr", out int dataOffset) &&
                descriptor.TryGetOffset("ThreadLocalData", "NonCollectibleTlsArrayData", out int arrayOffset)
                ? new ThreadStorageLayout(dataOffset, arrayOffset)
                : null;
        }

        const int ArrayOffset = 2 * sizeof(int);
        ulong threadOffset = (ulong)(ArrayOffset + (2 * _pointerSize));
        int? found = null;
        for (int offset = 0; offset < MaxThreadObjectScan; offset += _pointerSize)
        {
            int leading = 0;
            bool consistent = true;
            foreach (ClrThread thread in threads)
            {
                if (!_reader.ReadPointer(thread.Address + (ulong)offset, out ulong data))
                {
                    consistent = false;
                    break;
                }

                if (data == 0)
                {
                    continue;
                }

                if (!_reader.ReadPointer(data + threadOffset, out ulong back) || back != thread.Address)
                {
                    consistent = false;
                    break;
                }

                leading++;
            }

            if (consistent && leading > 0 && leading * 2 >= threads.Length)
            {
                if (found is not null)
                {
                    return null;
                }

                found = offset;
            }
        }

        return found is { } threadDataOffset ? new ThreadStorageLayout(threadDataOffset, ArrayOffset) : null;
    }

    // The object at the address when it is an array of objects.
    private ClrArray? ObjectArray(ulong address) =>
        address != 0 && _heap.GetObject(address) is { IsValid: true, Type.DisplayName: "System.Object[]" } array ? array.AsArray() : null;

    private bool InReachedObject(ulong address) =>
        _heap.GetSegmentByAddress(address) is not null &&
        _heap.FindPreviousObjectOnSegment(address + 1) is { IsValid: true } start &&
        _marks.IsReached(start.Address) &&
        start.Address + start.Size > address;

    private static IEnumerable<HeapRoot> HandleRoots(ClrRuntime runtime) =>
        runtime.EnumerateHandles()
            .Where(static h => HandleTable.IsRoot(h) && h.Object.IsValid)
            .Select(static h => new HeapRoot(RootKind.Handle, $"{HandleName(h.HandleKind)} to {h.Object.Type?.DisplayName ?? UnknownType}", h.Object.Address));

    private static IEnumerable<HeapRoot> FinalizerRoots(ClrHeap heap) =>
        FinalizationQueues.Ready(heap)
            .Where(static o => o.IsValid)
            .Select(static o => new HeapRoot(RootKind.FinalizerQueue, "finalization queue", o.Address));

    private static string HandleName(ClrHandleKind kind) => kind switch
    {
        ClrHandleKind.Pinned => "pinned handle",
        ClrHandleKind.AsyncPinned => "async pinned handle",
        ClrHandleKind.RefCounted => "ref-counted handle",
        ClrHandleKind.SizedRef => "sized-ref handle",
        _ => "strong handle",
    };

    // Objects of one type often come in a row, as array elements and list items do.
    private bool Collects(ClrType type)
    {
        if (!ReferenceEquals(type, _lastCollectedType))
        {
            ref bool collects = ref CollectionsMarshal.GetValueRefOrAddDefault(_collectedTypes!, type.MethodTable, out bool known);
            if (!known)
            {
                collects = _collect!(type);
            }

            (_lastCollectedType, _lastCollects) = (type, collects);
        }

        return _lastCollects;
    }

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
                ClrObject obj = GetObject(address);
                if (obj.Type is not { IsFree: false } type)
                {
                    if (obj.Type is null && _broken.Count < MaxBrokenReferences)
                    {
                        _broken.Add(address);
                    }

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

                if (_collected is not null && size >= _collectMinSize && Collects(type))
                {
                    _collected(address, size, type, root);
                }

                Record(obj, size, type, root, frame.Referrer);
                if (!HasReferences(obj, type))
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
                if ((!checkChildren || _marks.IsReached(child) || IsObject(child)) && _marks.AddReference(child) == Reach.First)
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
        if (obj.Type is not { IsFree: false } type || !HasReferences(obj, type))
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

    // The key of a dependent handle, such as that of a ConditionalWeakTable entry, keeps the handle's other object alive
    // as a field of its own would, also when its type has no reference fields, as a plain object made to be a key.
    // So does an object whose type can be unloaded keep the type's loader allocator, whose arrays hold what the type needs.
    private bool HasReferences(ClrObject obj, ClrType type) => type.ContainsPointers || type.IsCollectible || _dependentKeys.Contains(obj.Address);

    // Null for an array of references, whose elements ReadElements reads directly, unless a dependent handle adds one.
    private IEnumerator<ulong>? ReferencesOf(ClrObject obj, ClrType type) =>
        ShapeOf(type).ReferenceArray && !_dependentKeys.Contains(obj.Address) ? null : obj.EnumerateReferenceAddresses(carefully: true, considerDependantHandles: true).GetEnumerator();

    /// <summary>
    /// The next references at <paramref name="cursor"/>, at most a chunk, and moves it past them: every reference, null
    /// ones included, and those of an array straight from the dump, so a large array costs no more memory than a small
    /// one. With <paramref name="withoutStaticFields"/>, the slots of the runtime's storage for static fields are left
    /// out, as are null references and an object's references to itself: a static field is a root of its own in
    /// <see cref="RootReferences"/>. The span is a shared buffer, valid until the next call.
    /// </summary>
    internal ReadOnlySpan<ulong> NextReferences(ref ReferenceCursor cursor, bool withoutStaticFields = false)
    {
        if (cursor.Next == Unvisited)
        {
            ClrObject obj = _heap.GetObject(cursor.Address);
            cursor = obj.Type is { IsFree: false } type && HasReferences(obj, type)
                ? ReferenceCursor.At(obj, ReferencesOf(obj, type))
                : ReferenceCursor.After(obj.Address);
        }

        return cursor.IsDone ? []
            : withoutStaticFields ? NextChildren(cursor.Address, ref cursor.Next, cursor.References)
            : NextReferences(cursor.Address, ref cursor.Next, cursor.References, out _);
    }

    /// <summary>
    /// Whether the size or a reference of the object at <paramref name="address"/> is wrong. The lock or the sync block that its
    /// header names does not count: the collector does not need it, and ClrMD, which reads no sync blocks from .NET 11 dumps
    /// of Linux and macOS, takes every such header there for a wrong one. It checks the header last.
    /// </summary>
    private bool IsDamaged(ulong address) =>
        _heap.IsObjectCorrupted(address, out ObjectCorruption? found) &&
        found.Kind is not (ObjectCorruptionKind.SyncBlockMismatch or ObjectCorruptionKind.SyncBlockZero or ObjectCorruptionKind.InvalidThinlock);

    /// <summary>
    /// Whether an object that is not free space starts at <paramref name="address"/>, which a stack word or a stale
    /// object supplied and can be anywhere: only where a walk of its segment finds one. Asking the runtime for the type
    /// at any other address takes whatever is there for a method table, which can crash the runtime's data access
    /// library, or pass stale contents off as an object. Objects past a bad object in the segment are not taken.
    /// </summary>
    private bool IsObject(ulong address)
    {
        if (_heap.GetSegmentByAddress(address) is not { } segment)
        {
            return false;
        }

        ObjectMarks starts = _objectStarts ??= new ObjectMarks(_heap.Segments.Select(static s => s.ObjectRange), _pointerSize);
        if (_walkedSegments.Add(segment.ObjectRange.Start))
        {
            // Not carefully: after a bad object, a careful walk asks the runtime about every word until it finds a
            // method table, which is the call that crashes.
            foreach (ClrObject obj in segment.EnumerateObjects(carefully: false))
            {
                ThrowIfCancellationDue();
                if (obj.Type is { IsFree: false })
                {
                    starts.AddReference(obj.Address);
                }
            }
        }

        return starts.IsReached(address);
    }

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
    /// Counts references from the registers and stack of every thread that can hold references, and follows the objects
    /// only they reference. Reading precise stack roots can crash the DAC on some dumps, so each stack is scanned for
    /// words that hold the address of an object, from the thread's stack pointer up to the end of its stack (see
    /// <see cref="StackEnd"/>), or, where that is not known, up to the first page the dump lacks. The own stack of
    /// a thread that handles its crash on another (see <see cref="OtherThanOwnStack"/>) is scanned too, from where the
    /// crash interrupted it, or from the innermost frame there that the runtime's walk lists. A Windows dump can lack the
    /// registers of a thread that runs (see <see cref="ReadUnlisted"/>). A stale word, one that
    /// earlier work left behind, makes the object it points to look live and shared, so whatever owns that object seems
    /// to keep less alive: the stack of a thread that holds no references (see <see cref="HoldsNoReferences"/>) has only
    /// such words, and is not scanned. On the stack of a thread whose references are known (see
    /// <see cref="KnownReferences"/>), the other words wait for <see cref="AddLeftOnStacks"/>.
    /// </summary>
    private void AddStackRoots(ClrRuntime runtime, DumpSession? session, Stack<MarkFrame> pending)
    {
        byte[] context = new byte[ThreadRegisters.ContextSize];
        HashSet<uint>? osThreads = _reader is IThreadReader threadReader && threadReader.EnumerateOSThreadIds().ToHashSet() is { Count: > 0 } ids ? ids : null;
        _lostThreads = session?.Dac?.LostThreads(runtime) ?? 0;
        List<(ClrThread Thread, ulong StackPointer, ulong[] Registers, bool Listed)> stacks = [];
        foreach (ClrThread thread in runtime.Threads)
        {
            if (!thread.IsAlive || thread.OSThreadId == 0)
            {
                continue;
            }

            if (ThreadWalk.IsLost(thread))
            {
                _unscannedThreads.Add(thread);
                continue;
            }

            if (ThreadRegisters.Read(_reader, thread.OSThreadId, context) is not var (stackPointer, registers))
            {
                if (osThreads?.Contains(thread.OSThreadId) != false || MachOThreadStates.HidRegisters(runtime.DataTarget, thread.OSThreadId))
                {
                    _unscannedThreads.Add(thread);
                }
                else if (_reader.TargetPlatform != OSPlatform.Windows)
                {
                    // A Linux or macOS dump lists the threads of a process that is stopped: this one had exited.
                    ExitedThreads++;
                }
                else
                {
                    (ulong StackPointer, ulong[] Objects)? read = ReadUnlisted(thread);
                    if (read is var (innermost, objects))
                    {
                        stacks.Add((thread, innermost, objects, Listed: false));
                    }

                    if (read is null || thread.GCMode != GCMode.Preemptive)
                    {
                        _unscannedThreads.Add(thread);
                    }
                }

                continue;
            }

            stacks.Add((thread, stackPointer, registers, Listed: true));
        }

        CachedStackBounds? cachedBounds = FindCachedStackBounds(_reader, runtime, [.. stacks.Select(static s => (s.Thread.Address, s.StackPointer))]);
        Dictionary<ClrThread, ClrStackFrame[]> frameLists = stacks.ToDictionary(static s => s.Thread, static s => s.Listed ? ThreadWalk.Frames(s.Thread, maxFrames: ClrMapping.MaxStackDepth).ToArray() : []);

        // Only fields and GC handles have been followed so far, so what they lead to is told from what a stack alone holds.
        RuntimeDataDescriptor? descriptor = RuntimeDataDescriptor.TryRead(_reader, runtime.ClrInfo.ContractDescriptorAddress);
        int? protectedObjectsOffset = ProtectedObjectsOffset(descriptor);
        Dictionary<ClrThread, StackWords?> knownOf = stacks.Where(s => s.Listed && !HoldsNoReferences(s.Thread, frameLists[s.Thread], protectedObjectsOffset))
            .ToDictionary(static s => s.Thread, s => KnownReferences(s.Thread, frameLists[s.Thread], session, ProtectedObjects(s.Thread, descriptor)));

        // What the program's Main holds is followed before the other stacks, so that whatever it leads to is known by it.
        (ClrThread? main, ClrStackFrame? entryPoint) = stacks.Select(s => (s.Thread, Frame: EntryPointFrame(s.Thread, frameLists[s.Thread]))).FirstOrDefault(static s => s.Frame is not null);
        bool mainOnlyWaits = main is not null && !RunsMoreThanMain(frameLists[main], entryPoint!);
        if (main is not null && !mainOnlyWaits)
        {
            AddVariablesOfMain(main, session, entryPoint!, pending);
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * PageSize);
        HashSet<ulong> referenced = [];
        try
        {
            foreach ((ClrThread thread, ulong stackPointer, ulong[] registers, bool listed) in stacks.OrderBy(s => s.Thread != main))
            {
                ClrStackFrame[] frames = frameLists[thread];
                bool ofMain = mainOnlyWaits && thread == main;
                if (!knownOf.TryGetValue(thread, out StackWords? known) && listed)
                {
                    continue;
                }

                string rootName = StackRootName(thread.ManagedThreadId);
                _stackThreads.TryAdd(rootName, thread);
                referenced.Clear();
                var reported = new Lazy<HashSet<ulong>>(() => [.. ThreadWalk.Roots(thread).Select(static r => r.Object.Address)]);
                foreach (ulong register in registers)
                {
                    AddStackWord(register, rootName, ofMain, reported, known, pending, referenced);
                }

                // A method that runs keeps its assembly from being unloaded, though no word of the stack need say so.
                foreach (ClrType type in frames.Select(static f => f.Method?.Type).OfType<ClrType>().Where(static t => t.IsCollectible).Distinct())
                {
                    AddStackWord(LoaderAllocatorOf(type), rootName, ofMain, reported, known: null, pending, referenced);
                }

                ulong address = stackPointer & ~(ulong)(_pointerSize - 1);
                ulong stackEnd = StackEnd(thread, cachedBounds, address);
                bool scanned;
                if (OtherThanOwnStack(thread, cachedBounds, address) is var (ownLimit, ownBase))
                {
                    // The registers of the code that was interrupted are among the words of the stack its handler runs on.
                    SignalStack? handler = SignalStack.Find(_reader, _reader.Architecture, address, ownBase, MaxStackBytes);
                    Scan(address, handler?.End ?? stackEnd, rootName, ofMain, reported, known);
                    ulong interruptedAt = handler?.InterruptedAt
                        ?? frames.Select(static f => f.StackPointer).Where(sp => sp >= ownLimit && sp < ownBase).DefaultIfEmpty(ownBase).Min();
                    scanned = Scan(interruptedAt & ~(ulong)(_pointerSize - 1), ownBase, rootName, ofMain, reported, known);
                }
                else
                {
                    scanned = Scan(address, stackEnd, rootName, ofMain, reported, known);
                }

                if (!scanned && !_unscannedThreads.Contains(thread))
                {
                    _unscannedThreads.Add(thread);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        // Reads a stack from an address up to its end, or, where that is not known (0), up to the first page the dump lacks.
        // Whether the dump held any of it.
        bool Scan(ulong address, ulong stackEnd, string rootName, bool ofMain, Lazy<HashSet<ulong>> reported, StackWords? known)
        {
            bool knownBase = stackEnd != 0;
            ulong end = knownBase ? stackEnd : address + Math.Min(MaxStackBytes, ulong.MaxValue - address);
            bool held = false;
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
                    AddStackWord(_pointerSize == sizeof(ulong) ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes), rootName, ofMain, reported, known, pending, referenced);
                }

                address += (ulong)read;
                held = true;
            }

            return held;
        }
    }

    // The frame of the program's entry point, which starts the main thread's stack; from .NET 11 on a method of the runtime
    // calls it. The compiler's <Main>, which waits for an async Main, counts as well. The finalizer thread, in the background,
    // can start in a method of the program too, one whose name the dump can lack.
    private static ClrStackFrame? EntryPointFrame(ClrThread thread, ClrStackFrame[] frames) => thread.State.HasFlag(ClrThreadState.TS_Background) ? null
        : frames.Where(static f => f.Kind == ClrStackFrameKind.ManagedMethod && f.Method is not null)
            .Reverse()
            .SkipWhile(static f => f.Method is { Name: "CallEntryPoint", Type.Name: "System.Environment" })
            .FirstOrDefault() is { Method: { } method } outermost && ThreadTable.IsEntryPointName(ClrMapping.MethodName(method)) ? outermost : null;

    // Whether Main is in a call of another method of the program: not while it only waits, for its application to stop or
    // for its own async part.
    private static bool RunsMoreThanMain(ClrStackFrame[] frames, ClrStackFrame entryPoint) =>
        frames.Length == ClrMapping.MaxStackDepth ||
        frames.Where(f => f != entryPoint && f.Kind == ClrStackFrameKind.ManagedMethod).Select(static f => f.Method).OfType<ClrMethod>().Select(ClrMapping.MethodName)
            .Any(static name => ClrTasks.IsProgramMethod(name) && (ClrMapping.IsToken(name) || !ThreadTable.IsEntryPointName(name)));

    // Each reference has its frame, also when a method that the frame calls saved its register. The scan of the stack comes
    // to the same words later: the first of each is the reference followed here.
    private void AddVariablesOfMain(ClrThread thread, DumpSession? session, ClrStackFrame entryPoint, Stack<MarkFrame> pending)
    {
        if (thread.LastThrown is not null)
        {
            return;
        }

        foreach (ulong address in WithoutLeftovers(FrameReferences.Of(thread, session).Where(r => r.StackPointer == entryPoint.StackPointer)))
        {
            if (_marks.InHeap(address) && !_marks.IsReached(address) && IsObject(address) && !IsThreadStorage(address))
            {
                Mark(new HeapRoot(RootKind.Stack, StackRootName(thread.ManagedThreadId), address) { OfMain = true }, pending);
                _variablesOfMain.Add(address);
            }
        }
    }

    /// <summary>
    /// Where the innermost frame that holds references is on the stack of a thread that a Windows dump does not list, and
    /// the objects its frames hold; null when they are not known. The writer of such a dump lists the process's threads,
    /// stops them, and then copies its memory, so a thread that starts in between, such as a worker that a starved thread
    /// pool adds, is in the memory but has no registers. The runtime's data access library reads its references all the
    /// same: it starts from the frame that managed code leaves on the stack before it calls native code. A thread in
    /// cooperative mode has managed code inside that frame, whose references it does not report. It does not report those
    /// of a frame whose GC information the dump lacks either, so the stack is scanned from here on as others are. A thread
    /// that throws is not read, since that can crash the library.
    /// <para>
    /// A frame of the runtime's own, which has no instruction pointer, can be the first that the library meets, before it
    /// worked out any register, so it has no stack pointer either (see <see cref="WalkContextReader"/>). Such a frame is
    /// where the references it reports are, as when a thread of .NET Framework waits in <c>Monitor.Enter</c>.
    /// </para>
    /// </summary>
    private (ulong StackPointer, ulong[] Objects)? ReadUnlisted(ClrThread thread)
    {
        ClrStackRoot[] roots = thread.LastThrown is null
            ? [.. ThreadWalk.Roots(thread).Where(r => r.StackFrame is not null && !StackReport.RefersToStack(r, _heap, _reader))]
            : [];
        return roots.Length == 0
            ? null
            : (roots.Min(static r => r.StackFrame is { InstructionPointer: not 0 } managed ? managed.StackPointer : r.Address), [.. roots.Select(static r => r.Object.Address)]);
    }

    /// <summary>
    /// True when the garbage collector finds no references on a thread's stack or in its registers, so a word there that
    /// holds the address of an object is left from earlier work: the thread is in preemptive mode, in which it runs no
    /// code that holds references, <paramref name="frames"/>, its stack, has no managed method and no runtime frame that
    /// reports references, no exception is in flight on it, and the runtime's native code protects no object for it. A
    /// thread that throws runs managed code even where its walk shows none, as on a stack that overflowed, which the .NET
    /// 10 runtime on Windows walks no further than its handler's transition frame. Such are the garbage collector's
    /// background thread and an idle finalizer or tiered compilation thread, which wait in the runtime's native code. The
    /// collector reports a thread's references from its managed frames and runtime frames, as SOS's <c>gcroot</c> reads
    /// them, and from the objects the runtime's native code protects in a chain of its own, which only .NET 11 publishes
    /// where it starts (<paramref name="protectedObjectsOffset"/>, see <see cref="ProtectedObjectsOffset(ClrRuntime)"/>). Where it is
    /// not published, the chain is taken to be empty, as it is while such a thread waits for work.
    /// </summary>
    internal static bool HoldsNoReferences(ClrThread thread, IEnumerable<ClrStackFrame> frames, int? protectedObjectsOffset) =>
        thread.GCMode == GCMode.Preemptive &&
        frames.All(static frame => frame.Kind == ClrStackFrameKind.Runtime ? frame.FrameName == ThreadStartFrame : frame.Kind != ClrStackFrameKind.ManagedMethod && frame.Method is null) &&
        thread.LastThrown is null &&
        (protectedObjectsOffset is not { } offset ||
            (thread.Runtime.DataTarget.DataReader.ReadPointer(thread.Address + (ulong)offset, out ulong chain) && chain == 0));

    /// <summary>The words with which the stack of a thread refers to objects.</summary>
    /// <param name="Held">Those that the runtime reports, and those that a frame may hold whose GC information the dump lacks.</param>
    /// <param name="MayBeLeft">
    /// Of the latter, those with an object that a field or a GC handle leads to. The frame may be done with it, or the object
    /// was put later where another one was before, so the word says less of what keeps the object than the field does.
    /// </param>
    private sealed record StackWords(HashSet<ulong> Held, HashSet<ulong> MayBeLeft);

    /// <summary>
    /// The words with which the stack of a thread refers to objects, when they are known: any other word there that holds
    /// the address of an object is left from earlier work. They are known of a thread that waits in native code which a
    /// managed method called: it is in preemptive mode, all its frames of the runtime are those of such calls, its walk
    /// comes to the end of the stack, and no exception is in flight on it. Up to .NET 8 the waits of the core library, such as
    /// that of <c>Monitor.Enter</c>, are code of the runtime itself, whose frame reports the objects that it was given. The runtime then reports the references of each
    /// frame, but of one whose GC information the dump lacks, which <see cref="FrameReferences"/> reads itself. Its native
    /// code protects <paramref name="protectedObjects"/> for the thread, null when the dump lacks a part of their chain. Null
    /// for any other thread, and for a dump whose code <paramref name="session"/> cannot read, as one of .NET Framework.
    /// </summary>
    private StackWords? KnownReferences(ClrThread thread, ClrStackFrame[] frames, DumpSession? session, IReadOnlyList<ulong>? protectedObjects)
    {
        if (session?.Dac is null || thread.GCMode != GCMode.Preemptive || thread.LastThrown is not null || protectedObjects is null ||
            frames is not [{ FrameName: { } waits }, ..] || !(waits == NativeCallFrame || waits.StartsWith(HelperFrame, StringComparison.Ordinal)) ||
            frames.Skip(1).Any(static frame => frame is { Kind: ClrStackFrameKind.Runtime, FrameName: not (NativeCallFrame or ThreadStartFrame) }) ||
            (frames[^1].FrameName != ThreadStartFrame && EntryPointFrame(thread, frames) is null))
        {
            return null;
        }

        (ulong Address, ulong StackPointer, bool Reported)[] references = [.. FrameReferences.Of(thread, session), .. protectedObjects.Select(static address => (address, StackPointer: 0UL, Reported: true))];
        HashSet<ulong> held = WithoutLeftovers(references);
        HashSet<ulong> reported = [.. references.Where(static r => r.Reported).Select(static r => r.Address)];
        return new StackWords(held, [.. held.Where(word => !reported.Contains(word) && _marks.IsReached(word))]);
    }

    /// <summary>
    /// The objects that <paramref name="references"/> refer to, less each that the runtime did not report and that another
    /// word of the same frame leads to. A method keeps in its frame what it is done with, such as the array of a loop that
    /// ended, and only GC information tells so. What the method still works with leads to that array: the thread holds it
    /// all the same, but as a reference of its own the word would hide the field that holds it.
    /// </summary>
    private HashSet<ulong> WithoutLeftovers(IEnumerable<(ulong Address, ulong StackPointer, bool Reported)> references)
    {
        HashSet<ulong> held = [];
        foreach (IGrouping<ulong?, (ulong Address, ulong StackPointer, bool Reported)> frame in references.GroupBy(static r => r.Reported ? (ulong?)null : r.StackPointer))
        {
            if (frame.Key is null)
            {
                held.UnionWith(frame.Select(static r => r.Address));
                continue;
            }

            // The arrays that the runtime keeps thread-static values in lead to objects of the program, but no method holds one.
            ulong[] words = [.. frame.Select(static r => r.Address).Where(address => IsObject(address) && !IsThreadStorage(address)).Distinct()];
            HashSet<ulong> kept = [.. words];
            if (words.Length > 1)
            {
                ILookup<ulong, ulong> leadersOf = LeadersOf(words);
                foreach (ulong word in words.Where(word => AnyLeadsTo(word, leadersOf, kept)))
                {
                    kept.Remove(word);
                }
            }

            held.UnionWith(kept);
        }

        return held;
    }

    // Of words that lead to each other, one is kept: what led to a word that is not kept leads to all that it does.
    private static bool AnyLeadsTo(ulong word, ILookup<ulong, ulong> leadersOf, HashSet<ulong> kept)
    {
        HashSet<ulong> seen = [word];
        Stack<ulong> pending = new([word]);
        while (pending.TryPop(out ulong next))
        {
            foreach (ulong leader in leadersOf[next].Where(seen.Add))
            {
                if (kept.Contains(leader))
                {
                    return true;
                }

                pending.Push(leader);
            }
        }

        return false;
    }

    /// <summary>
    /// By each of <paramref name="words"/>, which refer to objects, the others that lead to it, as far as a search from all
    /// of them at once finds in <see cref="MaxLeads"/> references. An object that several lead to counts for the nearest.
    /// </summary>
    private ILookup<ulong, ulong> LeadersOf(ulong[] words)
    {
        HashSet<(ulong Leader, ulong Word)> found = [];
        HashSet<ulong> ends = [.. words];
        Dictionary<ulong, ulong> leaderOf = words.ToDictionary(static word => word);
        Queue<ulong> pending = new(words);
        int looked = 0;
        while (looked < MaxLeads && pending.TryDequeue(out ulong address))
        {
            ThrowIfCancellationDue();
            ulong leader = leaderOf[address];
            var cursor = ReferenceCursor.Before(address);
            do
            {
                ReadOnlySpan<ulong> children = NextReferences(ref cursor, withoutStaticFields: true);
                looked += children.Length + 1;
                foreach (ulong child in children)
                {
                    if (ends.Contains(child))
                    {
                        found.Add((leader, child));
                    }
                    else if (!leaderOf.ContainsKey(child) && (_marks.IsReached(child) || IsObject(child)))
                    {
                        leaderOf.Add(child, leader);
                        pending.Enqueue(child);
                    }
                }
            }
            while (looked < MaxLeads && !cursor.IsDone);
        }

        return found.ToLookup(static f => f.Word, static f => f.Leader);
    }

    /// <summary>
    /// The objects that the runtime's native code protects for a thread, such as the arguments of <c>Main</c> while it runs;
    /// null when the dump lacks a part of their chain. None where the runtime does not publish the chain, as before .NET 11.
    /// </summary>
    private static List<ulong>? ProtectedObjects(ClrThread thread, RuntimeDataDescriptor? descriptor)
    {
        if (descriptor is null ||
            !descriptor.TryGetOffset("Thread", "GCFrame", out int first) || !descriptor.TryGetOffset("GCFrame", "Next", out int next) ||
            !descriptor.TryGetOffset("GCFrame", "ObjRefs", out int slots) || !descriptor.TryGetOffset("GCFrame", "NumObjRefs", out int count))
        {
            return [];
        }

        IDataReader reader = thread.Runtime.DataTarget.DataReader;
        List<ulong> objects = [];
        if (!reader.ReadPointer(thread.Address + (ulong)first, out ulong link))
        {
            return null;
        }

        for (int links = 0; link != 0; links++)
        {
            if (links == MaxProtectingFrames || !reader.ReadPointer(link + (ulong)slots, out ulong slot) || !reader.Read(link + (ulong)count, out uint number) || number > MaxProtectingFrames)
            {
                return null;
            }

            for (uint i = 0; i < number; i++)
            {
                if (!reader.ReadPointer(slot + (i * (ulong)reader.PointerSize), out ulong address))
                {
                    return null;
                }

                objects.Add(address);
            }

            if (!reader.ReadPointer(link + (ulong)next, out link))
            {
                return null;
            }
        }

        return objects;
    }

    /// <summary>
    /// Where the runtime's native thread object points to the chain of objects its native code protects from the garbage
    /// collector (<c>GCPROTECT</c>); null when the runtime does not publish it, as before .NET 11.
    /// </summary>
    internal static int? ProtectedObjectsOffset(ClrRuntime runtime) =>
        ProtectedObjectsOffset(RuntimeDataDescriptor.TryRead(runtime.DataTarget.DataReader, runtime.ClrInfo.ContractDescriptorAddress));

    private static int? ProtectedObjectsOffset(RuntimeDataDescriptor? descriptor) =>
        descriptor?.TryGetOffset("Thread", "GCFrame", out int offset) == true ? offset : null;

    /// <summary>
    /// Where the stack of <paramref name="thread"/> ends above <paramref name="stackPointer"/>; 0 when not known. A
    /// Windows dump records it in the thread's environment block. Other dumps do not, and memory past a thread's stack
    /// can be another mapping the kernel merged with it, such as a malloc arena that holds the finalization queue, so a
    /// scan to the first missing page would make every object such memory points to look live. The runtime caches the
    /// bounds of each thread's stack (see <see cref="FindCachedStackBounds"/>); on x64 Linux the thread's control block
    /// also ends the stack.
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
    /// The lowest address and the end of the own stack of <paramref name="thread"/> when <paramref name="stackPointer"/> is
    /// on another; null when it is not, or the bounds are not known. On Linux the runtime handles a fault in native code on
    /// a stack for signals (see <see cref="SignalStack"/>) and a stack overflow on one that it allocates for it, and writes
    /// the crash dump from there.
    /// </summary>
    private (ulong Limit, ulong Base)? OtherThanOwnStack(ClrThread thread, CachedStackBounds? cachedBounds, ulong stackPointer) =>
        _reader.TargetPlatform == OSPlatform.Linux && cachedBounds is { } bounds &&
        _reader.ReadPointer(thread.Address + (ulong)bounds.BaseOffset, out ulong ownBase) && ownBase != 0 &&
        _reader.ReadPointer(thread.Address + (ulong)bounds.LimitOffset, out ulong ownLimit) &&
        (stackPointer < ownLimit || stackPointer >= ownBase) ? (ownLimit, ownBase) : null;

    /// <summary>
    /// Where the runtime keeps the stack bounds it cached for each thread in its native thread object: where its data
    /// descriptor says, from .NET 11 on, else where <see cref="ScanCachedStackBounds"/> finds them.
    /// </summary>
    internal static CachedStackBounds? FindCachedStackBounds(IDataReader reader, ClrRuntime runtime, IReadOnlyList<(ulong ThreadAddress, ulong StackPointer)> threads)
    {
        if (RuntimeDataDescriptor.TryRead(reader, runtime.ClrInfo.ContractDescriptorAddress) is { } descriptor &&
            descriptor.TryGetOffset("Thread", "CachedStackBase", out int baseOffset) && descriptor.TryGetOffset("Thread", "CachedStackLimit", out int limitOffset))
        {
            return new CachedStackBounds(baseOffset, limitOffset);
        }

        return runtime.ClrInfo.Flavor == ClrFlavor.Core && ScanCachedStackBounds(reader, threads) is { } found
            ? new CachedStackBounds(found, found + reader.PointerSize)
            : null;
    }

    /// <summary>
    /// The offset in the runtime's native thread object of the stack base it caches, followed by the stack limit; null
    /// when no single offset fits. It is the only offset where every thread holds either nothing or two page-aligned
    /// addresses no more than <see cref="MaxStackBytes"/> apart, the base above the limit, and where the stack pointers
    /// of more than half the threads lie between them: not all, since a thread can run on another stack, such as a
    /// signal handler's.
    /// </summary>
    internal static int? ScanCachedStackBounds(IMemoryReader memory, IReadOnlyList<(ulong ThreadAddress, ulong StackPointer)> threads)
    {
        int pointerSize = memory.PointerSize;
        int? found = null;
        for (int offset = 0; offset + (2 * pointerSize) <= MaxThreadObjectScan; offset += pointerSize)
        {
            int around = 0;
            bool consistent = true;
            foreach ((ulong threadAddress, ulong stackPointer) in threads)
            {
                if (!memory.ReadPointer(threadAddress + (ulong)offset, out ulong stackBase) || !memory.ReadPointer(threadAddress + (ulong)(offset + pointerSize), out ulong stackLimit))
                {
                    consistent = false;
                    break;
                }

                if (stackBase == 0 && stackLimit == 0)
                {
                    continue;
                }

                if (stackBase <= stackLimit || stackBase - stackLimit > MaxStackBytes || stackBase % PageSize != 0 || stackLimit % PageSize != 0)
                {
                    consistent = false;
                    break;
                }

                around += stackLimit <= stackPointer && stackPointer < stackBase ? 1 : 0;
            }

            if (consistent && around * 2 > threads.Count)
            {
                if (found is not null)
                {
                    return null;
                }

                found = offset;
            }
        }

        return found;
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

    // A word with the address of a damaged object is most often left from earlier work: what the object references has been
    // freed or moved since. It counts when the runtime reports it too, as when a native copy damaged an object in use.
    // reported: the objects that the runtime reports for the thread's stack.
    // known: the only words of the stack that refer to objects; null when any can.
    // referenced: the objects the thread's stack was already found to reference.
    private void AddStackWord(ulong word, string rootName, bool ofMain, Lazy<HashSet<ulong>> reported, StackWords? known, Stack<MarkFrame> pending, HashSet<ulong> referenced)
    {
        if (_variablesOfMain.Remove(word))
        {
            ofMain = true;
        }
        else if (known?.Held.Contains(word) == false)
        {
            if (_marks.InHeap(word))
            {
                _leftOnStacks.Add((word, rootName, ofMain));
            }

            return;
        }
        else if (_marks.IsReached(word))
        {
            _marks.AddReferrer(word);
        }
        else if (word % (ulong)_pointerSize == 0 && _marks.InHeap(word) && IsObject(word) && (!IsDamaged(word) || reported.Value.Contains(word)) && !IsThreadStorage(word))
        {
            Mark(new HeapRoot(RootKind.Stack, rootName, word) { OfMain = ofMain }, pending);
        }
        else
        {
            return;
        }

        if (referenced.Add(word))
        {
            _rootReferences.Add(new HeapRoot(RootKind.Stack, rootName, word) { OfMain = ofMain, MayBeLeft = known?.MayBeLeft.Contains(word) == true });
        }
    }

    /// <summary>
    /// Follows the objects that only a word left on a stack refers to: the garbage collector would free them, but earlier
    /// work of the thread used them, and what a thread worked with says more than their absence. An object that something
    /// else keeps alive gets no reference from such a word, so that what does keep it is seen as its only owner.
    /// </summary>
    private void AddLeftOnStacks(Stack<MarkFrame> pending)
    {
        var none = new Lazy<HashSet<ulong>>(static () => []);
        HashSet<ulong> referenced = [];
        foreach ((ulong word, string rootName, bool ofMain) in _leftOnStacks)
        {
            if (!_marks.IsReached(word))
            {
                AddStackWord(word, rootName, ofMain, none, known: null, pending, referenced);
            }
        }

        _leftOnStacks.Clear();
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
            if (invocations >= MinTargets)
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
            // Not by the type of its elements: where the dump lost a part of that type, ClrMD takes a struct for a class.
            bool referenceArray = type is { IsArray: true, ElementType: ClrElementType.SZArray, ContainsPointers: true } && type.ComponentSize == _pointerSize;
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

    // A struct's thread-static value is a box in the slot.
    private static IEnumerable<(string Name, ClrThreadStaticField Field)> StructFields(ClrType type) =>
        type.ThreadStaticFields.Where(static f => f.ElementType == ClrElementType.Struct).Select(f => (QualifiedName(type, f), f));

    private static string QualifiedName(ClrType type, ClrField field) => $"{type.DisplayName}.{FieldName(field)}";

    /// <summary>The static field that a root's name gives, with the type that declares it; null when no type of the program has it.</summary>
    internal (ClrType Type, ClrField Field)? StaticFieldOf(string rootName) => _heap.Runtime.EnumerateModules().SelectMany(TypesWithStaticFields).Concat(_ofGenericTypes)
        .Where(t => t.DisplayName is { } type && rootName.StartsWith(type, StringComparison.Ordinal))
        .SelectMany(static t => t.StaticFields.Cast<ClrField>().Concat(t.ThreadStaticFields).Select(f => (Type: t, Field: f)))
        .Where(f => QualifiedName(f.Type, f.Field) == rootName)
        .Select(static f => ((ClrType, ClrField)?)f)
        .FirstOrDefault();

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

    /// <summary>
    /// The types a module lists that have thread-static fields that hold objects, by method table and by definition, and
    /// the struct fields among them and their instantiations', whose values are boxes.
    /// </summary>
    private sealed record ThreadStaticDefinitions(HashSet<ulong> Types, HashSet<(ulong Module, int Token)> Definitions, List<(string Name, ClrThreadStaticField Field)> Structs);

    /// <summary>The array of arrays that keeps a thread's thread-static values, and the arrays with the values in it.</summary>
    private readonly record struct ThreadStorage(ClrThread Thread, ClrArray Array, ClrArray[] Containers);

    /// <summary>A value in a thread's thread-static storage, and its slot.</summary>
    private readonly record struct StoredValue(ClrThread Thread, ulong Slot, ClrObject Value);

    /// <summary>Offsets of a thread's thread-local data in the runtime's thread, and of its storage array in that data.</summary>
    private readonly record struct ThreadStorageLayout(int DataOffset, int ArrayOffset);

    /// <summary>Offsets of the stack base and limit the runtime caches in its native thread object.</summary>
    internal readonly record struct CachedStackBounds(int BaseOffset, int LimitOffset);

    // Next is Unvisited before the object is counted, Done after its last reference, and otherwise the next element
    // of an array of references, or 0 while References has more to yield. OwnedFrame uses the same encoding.
    private readonly record struct MarkFrame(ulong Address, ulong Referrer, int Next, IEnumerator<ulong>? References = null);

    private record struct OwnedFrame(ulong Address, int Parent)
    {
        public int Next = Unvisited;

        public IEnumerator<ulong>? References;

        public long Bytes;
    }

    /// <summary>
    /// Where a walk is in the references of one object, for <see cref="NextReferences(ref ReferenceCursor, bool)"/>, with
    /// <see cref="MarkFrame"/>'s encoding of <c>Next</c>.
    /// </summary>
    internal struct ReferenceCursor
    {
        private ReferenceCursor(ulong address, int next, IEnumerator<ulong>? references)
        {
            Address = address;
            Next = next;
            References = references;
        }

        public ulong Address { get; }

        public readonly bool IsDone => Next == Done;

        internal IEnumerator<ulong>? References { get; }

        internal int Next;

        /// <summary>A cursor before the first reference of the object at <paramref name="address"/>.</summary>
        public static ReferenceCursor Before(ulong address) => new(address, Unvisited, null);

        internal static ReferenceCursor At(ClrObject obj, IEnumerator<ulong>? references) => new(obj.Address, 0, references);

        internal static ReferenceCursor After(ulong address) => new(address, Done, null);
    }
}

/// <summary>Receives the references of an object from <see cref="HeapGraph.VisitChildren{TVisitor}"/>.</summary>
internal interface IChildVisitor
{
    /// <summary>The next references; the span is valid only during the call.</summary>
    void Visit(scoped ReadOnlySpan<ulong> children);
}

/// <summary>A static or thread-static field that holds an object.</summary>
/// <param name="Root">The field as a root.</param>
/// <param name="Slot">Where the runtime keeps the field.</param>
/// <param name="LoaderAllocator">What the field lives as long as; 0 when it lives until the process, or its thread, ends.</param>
internal sealed record StaticRoot(HeapRoot Root, ulong Slot, ulong LoaderAllocator);

/// <summary>Receives a live object that a <see cref="HeapGraph"/> collects, with the root that first reached it.</summary>
internal delegate void CollectedObject(ulong address, ulong size, ClrType type, HeapRoot root);

/// <summary>A GC root the heap was followed from. <c>Name</c> is <c>Namespace.Type.Field</c> for a static or thread-static field.</summary>
internal sealed record HeapRoot(RootKind Kind, string Name, ulong Object)
{
    /// <summary>Whether the root is a static or thread-static field, whose name is the field's ID.</summary>
    public bool IsField => Kind is RootKind.StaticField or RootKind.ThreadStatic;

    /// <summary>
    /// The root as a sentence names it after "in". What a GC handle refers to is the object itself, or an array of the
    /// runtime's that holds static fields the dump does not name, so its type adds nothing.
    /// </summary>
    public string Place => Kind == RootKind.Handle ? "a GC handle" : Name;

    /// <summary>Whether the root is a variable of the program's <c>Main</c>, which lives as long as the process does.</summary>
    public bool OfMain { get; init; }

    /// <summary>
    /// Whether the root is a word on a stack that its frame may be done with, while a field or a GC handle leads to the
    /// object: how much each root keeps alive is then told without it.
    /// </summary>
    public bool MayBeLeft { get; init; }

    /// <summary>Whether the root goes when a method returns: a thread's stack, except where <c>Main</c> holds the object.</summary>
    public bool IsPassing => Kind == RootKind.Stack && !OfMain;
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
