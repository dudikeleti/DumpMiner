// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The objects of a dump's heap whose finalizers are still to run, as <c>dumpminer finalizer --json</c> writes it: those
/// the garbage collector found unreachable and queued for the finalizer thread, and those registered for finalization
/// that are still in use.
/// </summary>
public sealed record FinalizerQueueReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the queues were read and every runtime in the dump was opened; partial when the queues were read but
    /// another runtime could not be opened, or a damaged dump lost a part of them; failed when they were not read.
    /// <see cref="ReasonCode"/> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the queues were not read, or not all of them (<c>dump-damaged</c>); null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The thread that runs finalizers; null when the runtime names none.</summary>
    public required ThreadRef? FinalizerThread { get; init; }

    /// <summary>
    /// Number of objects queued for the finalizer thread: garbage whose finalizers have not run yet. They stay in memory,
    /// with everything they reference, until their finalizers run.
    /// </summary>
    public required long Ready { get; init; }

    /// <summary>
    /// Number of objects registered for finalization that are not queued: in use, or garbage that no collection of their
    /// generation has found yet. An object whose finalizer <c>GC.SuppressFinalize</c> turned off stays registered.
    /// </summary>
    public required long Registered { get; init; }

    /// <summary>The objects of both kinds by type, most objects first; empty when the queues were not read.</summary>
    public required IReadOnlyList<FinalizableType> Types { get; init; }

    /// <summary>
    /// The objects that pass the filters: the queued ones first, in the order the runtime's queue stores them, as SOS
    /// finalizequeue lists them (the finalizer thread takes the last one first, and those with a critical finalizer after
    /// all others), then the registered ones; null when the queues were not read.
    /// </summary>
    public required FinalizableObjectList? Objects { get; init; }

    /// <summary>
    /// Each GC heap's finalization queue as it lies in memory: one array of pointer-sized slots, one for each object,
    /// split into parts that follow one another; empty when the queues were not read. A workstation GC has one heap.
    /// Null only in a document older than version 1.1, which lacks it.
    /// </summary>
    public IReadOnlyList<FinalizationQueueLayout>? Queues { get; init; }

    /// <summary>Reads the finalization queues of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">Which objects to list.</param>
    /// <param name="cancellationToken">Cancels reading the queues.</param>
    /// <exception cref="ArgumentException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static FinalizerQueueReport Read(DumpSession session, FinalizerQueueOptions options, CancellationToken cancellationToken = default) =>
        FinalizationQueues.Take(session, cancellationToken).Report(options);
}

/// <summary>The objects of one type whose finalizers are still to run.</summary>
/// <param name="Type">Full name of the type.</param>
/// <param name="Ready">Number of its objects queued for the finalizer thread.</param>
/// <param name="Registered">Number of its objects registered for finalization and not queued.</param>
/// <param name="Bytes">Bytes of all those objects, each counted by its own size.</param>
public sealed record FinalizableType(string Type, long Ready, long Registered, long Bytes);

/// <summary>Objects whose finalizers are still to run.</summary>
/// <param name="Total">Number of objects that pass the filters.</param>
/// <param name="Skip">Number of objects before <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether objects follow <see cref="Items"/>.</param>
/// <param name="Items">The objects.</param>
public sealed record FinalizableObjectList(long Total, int Skip, bool Truncated, IReadOnlyList<FinalizableObject> Items);

/// <summary>An object whose finalizer is still to run.</summary>
public sealed record FinalizableObject
{
    /// <summary>Where it starts.</summary>
    public required string Address { get; init; }

    /// <summary>Full name of its type.</summary>
    public required string Type { get; init; }

    /// <summary>Its size in bytes, with its header.</summary>
    public required long Size { get; init; }

    /// <summary>The part of the heap it is in; null when the dump does not say.</summary>
    public required ObjectGeneration? Generation { get; init; }

    /// <summary>Whether it is queued for the finalizer thread rather than only registered.</summary>
    public required bool Ready { get; init; }

    /// <summary>
    /// The part of the finalization queue that holds it: the generation the next collection of which checks it, or
    /// ready, with or without a critical finalizer.
    /// Null only in a document older than version 1.1, which lacks it.
    /// </summary>
    public FinalizationQueuePart? Part { get; init; }

    /// <summary>
    /// The slot of the queue that holds the object's address.
    /// Null only in a document older than version 1.1, which lacks it.
    /// </summary>
    public string? Slot { get; init; }

    /// <summary>
    /// The GC heap whose queue holds it: 0 under the workstation GC, which has one.
    /// Null only in a document older than version 1.1, which lacks it.
    /// </summary>
    public int? Heap { get; init; }

    /// <summary>
    /// Whether <c>GC.SuppressFinalize</c> turned its finalizer off: the finalizer-run bit of its header word is set. A
    /// registered object whose finalizer is off is dropped from the queue, without running it, by the collection that
    /// finds it is garbage; a ready one is skipped by the finalizer thread.
    /// Null only in a document older than version 1.1, which lacks it.
    /// </summary>
    public bool? FinalizerSuppressed { get; init; }

    /// <summary>
    /// For a ready object, its place in the order the finalizer thread takes ready objects, 1 for the next one: from the
    /// last slot of each heap's ready part back to the first, heap after heap, then the critical parts the same way. One
    /// whose finalizer was suppressed is taken in its turn and skipped, not run. The order holds while the queue stays
    /// as it is: each object with a finalizer made after the dump, by any thread, moves the first object of each ready
    /// part to its end, where the thread takes it next, and a collection that finds more of them garbage moves those in
    /// at the start of the ready part. Null for a registered object.
    /// Null also in a document older than version 1.1, which lacks it.
    /// </summary>
    public long? Order { get; init; }
}

/// <summary>A GC heap's finalization queue as it lies in memory.</summary>
/// <param name="Heap">The GC heap the queue belongs to.</param>
/// <param name="Parts">
/// Its parts in address order, each right after the one before: the registered objects of the large object heap (when
/// the runtime's queue has a pinned object heap part before it, which no list includes), of generation 2, 1 and 0, then
/// the ready ones with a critical finalizer and the other ready ones.
/// </param>
public sealed record FinalizationQueueLayout(int Heap, IReadOnlyList<FinalizationQueueRange> Parts);

/// <summary>A part of a finalization queue: its slots, from <paramref name="Start"/> up to, not including, <paramref name="End"/>.</summary>
/// <param name="Part">Which part.</param>
/// <param name="Start">Its first slot.</param>
/// <param name="End">The slot after its last: where the next part starts.</param>
/// <param name="Count">Its number of slots, each the address of an object.</param>
public sealed record FinalizationQueueRange(FinalizationQueuePart Part, string Start, string End, long Count);

/// <summary>A part of a finalization queue. New parts may be added; treat an unknown part as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<FinalizationQueuePart>))]
public enum FinalizationQueuePart
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Registered objects of the large object heap, which a collection of generation 2 checks.</summary>
    LargeObjectHeap,

    /// <summary>Registered objects of generation 2.</summary>
    Generation2,

    /// <summary>Registered objects of generation 1.</summary>
    Generation1,

    /// <summary>Registered objects of generation 0, where a new object with a finalizer is registered.</summary>
    Generation0,

    /// <summary>Ready objects whose type derives from <c>CriticalFinalizerObject</c>: they run after all other ready objects.</summary>
    ReadyCritical,

    /// <summary>Ready objects, found to be garbage, whose finalizers have not run: the finalizer thread takes the last first.</summary>
    Ready,
}

/// <summary>Which objects a <see cref="FinalizerQueueReport"/> lists.</summary>
public sealed record FinalizerQueueOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>Only objects queued for the finalizer thread.</summary>
    public bool ReadyOnly { get; init; }

    /// <summary>Only objects whose type has this full name; every type when null.</summary>
    public string? Type { get; init; }

    /// <summary>Number of objects to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most objects listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(FinalizerQueueOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
    }
}

/// <summary>
/// The finalization queues of a dump, read once, from which reports with different filters and pages are listed: an
/// engine keeps it while its dump is open.
/// </summary>
public sealed class FinalizationQueues
{
    private readonly DumpSummary _dump;
    private readonly OutcomeReason? _reason;
    private readonly ClrHeap? _heap;
    private readonly ThreadRef? _finalizer;

    // Ready objects first, in queue order, then registered ones, each once.
    private readonly List<Entry> _objects;
    private readonly long _ready;
    private readonly IReadOnlyList<FinalizationQueueLayout> _queues;

    private FinalizationQueues(DumpSummary dump, OutcomeReason? reason, ClrHeap? heap, ThreadRef? finalizer, List<Entry> objects, IReadOnlyList<FinalizationQueueLayout> queues) =>
        (_dump, _reason, _heap, _finalizer, _objects, _ready, _queues) = (dump, reason, heap, finalizer, objects, objects.LongCount(static o => o.Ready), queues);

    /// <summary>An object of a queue, with where the queue holds it.</summary>
    private sealed record Entry(ulong Address, string Type, ulong Size, FinalizationQueuePart Part, ulong Slot, int Heap, bool Suppressed, long? Order)
    {
        public bool Ready => Part is FinalizationQueuePart.Ready or FinalizationQueuePart.ReadyCritical;
    }

    /// <summary>Reads the finalization queues of an open dump.</summary>
    /// <param name="session">The open dump; it stays open while the queue is used.</param>
    /// <param name="cancellationToken">Cancels reading the queues.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static FinalizationQueues Take(DumpSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new FinalizationQueues(dump, shortfall, null, null, [], []);
        }

        ClrRuntime runtime = session.Runtime!;
        ClrHeap heap = runtime.Heap;
        IDataReader memory = runtime.DataTarget.DataReader;
        uint pointer = (uint)memory.PointerSize;
        List<FinalizationQueueLayout> queues = [];
        List<(ClrObject Object, FinalizationQueuePart Part, ulong Slot, int Heap)> slots = [];
        foreach (ClrSubHeap subHeap in heap.SubHeaps)
        {
            List<FinalizationQueueRange> parts = [];
            foreach ((FinalizationQueuePart part, ulong start, ulong end) in PartsOf(subHeap.FinalizationPointers))
            {
                parts.Add(new FinalizationQueueRange(part, Hex.Address(start), Hex.Address(end), (long)((end - start) / pointer)));
                for (ulong slot = start, last = InDump(heap, new(start, end)).End; slot < last; slot += pointer)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (memory.ReadPointer(slot) is not 0 and var address && heap.GetObject(address) is { IsValid: true } obj)
                    {
                        slots.Add((obj, part, slot, subHeap.Index));
                    }
                }
            }

            queues.Add(new FinalizationQueueLayout(subHeap.Index, parts));
        }

        Dictionary<ulong, long> order = TakingOrder(slots.Where(static s => s.Part is FinalizationQueuePart.Ready or FinalizationQueuePart.ReadyCritical).Select(static s => (s.Part, s.Slot, s.Heap)));

        // An object registered twice has two slots; it is listed once, ready if either slot is, at its first one in the
        // list's order: the ready parts first, in queue order, then the registered ones.
        List<Entry> objects = [];
        HashSet<ulong> seen = [];
        foreach ((ClrObject obj, FinalizationQueuePart part, ulong slot, int heapIndex) in slots.OrderBy(static s => s.Part is FinalizationQueuePart.Ready or FinalizationQueuePart.ReadyCritical ? 0 : 1))
        {
            if (seen.Add(obj.Address))
            {
                bool suppressed = memory.Read(obj.Address - sizeof(uint), out uint header) && (header & FinalizerRun) != 0;
                objects.Add(new Entry(obj.Address, obj.Type?.DisplayName ?? HeapGraph.UnknownType, obj.Size, part, slot, heapIndex, suppressed, order.TryGetValue(slot, out long place) ? place : null));
            }
        }

        ThreadRef? finalizer = runtime.Threads.FirstOrDefault(t => t.IsFinalizer) is { } thread ? ClrMapping.Thread(thread) : null;
        return new FinalizationQueues(dump, IsLost(heap) ? OutcomeReason.DumpDamaged : null, heap, finalizer, objects, queues);
    }

    /// <summary>Whether a damaged dump lacks a slot of a queue; the runtime leaves no slot between its fill pointers empty.</summary>
    internal static bool IsLost(ClrHeap heap) => heap.SubHeaps.Any(subHeap => PartsOf(subHeap.FinalizationPointers).Any(part => Slots(heap, part.Start, part.End).Contains(0UL)));

    /// <summary>The objects that the runtime runs the finalizer of when nothing refers to them any more.</summary>
    internal static IEnumerable<ClrObject> Registered(ClrHeap heap) => Objects(heap, static h => h.FinalizerQueueObjects);

    /// <summary>The objects that wait for the finalizer thread.</summary>
    internal static IEnumerable<ClrObject> Ready(ClrHeap heap) => Objects(heap, static h => h.FinalizerQueueRoots);

    /// <summary>How many slots the queue has for the objects that wait for the finalizer thread, also where the dump lost the object.</summary>
    internal static long CountReady(ClrHeap heap) =>
        heap.SubHeaps.Select(static h => h.FinalizerQueueRoots)
            .Select(r => r.End > r.Start && r.End - r.Start > MostLost ? InDump(heap, r) : r)
            .Sum(r => r.End > r.Start ? (long)((r.End - r.Start) / (uint)heap.Runtime.DataTarget.DataReader.PointerSize) : 0);

    private static IEnumerable<ClrObject> Objects(ClrHeap heap, Func<ClrSubHeap, MemoryRange> part) =>
        heap.SubHeaps.Select(h => InDump(heap, part(h))).SelectMany(r => Slots(heap, r.Start, r.End)).Where(static a => a != 0).Select(a => heap.GetObject(a)).Where(static o => o.Type is not null);

    // A part of the queue as far as the dump has it. A damaged one can have anything as the ends, such as all memory in between,
    // and ClrMD goes through that slot by slot.
    private static MemoryRange InDump(ClrHeap heap, MemoryRange part)
    {
        IDataReader memory = heap.Runtime.DataTarget.DataReader;
        ulong end = part.Start;
        for (ulong offset = 0; part.End > part.Start && offset < part.End - part.Start && part.Start + offset - end < MostLost; offset += PageSize)
        {
            if (memory.ReadPointer(part.Start + offset, out _))
            {
                end = part.Start + Math.Min(offset + PageSize, part.End - part.Start);
            }
        }

        return new(part.Start, end);
    }

    // What the slots from the one address to the other hold; 0 for one that cannot be read.
    private static IEnumerable<ulong> Slots(ClrHeap heap, ulong start, ulong end)
    {
        IDataReader memory = heap.Runtime.DataTarget.DataReader;
        for (ulong slot = start; slot < end; slot += (uint)memory.PointerSize)
        {
            yield return memory.ReadPointer(slot);
        }
    }

    private const ulong PageSize = 4096;

    // A queue with such a gap has nothing behind it.
    private const ulong MostLost = 1 << 28;

    // The bit of the header word GC.SuppressFinalize sets (BIT_SBLK_FINALIZER_RUN in syncblk.h). Strings reuse it on
    // some runtimes, but a string has no finalizer, so no string is in a finalization queue.
    private const uint FinalizerRun = 0x40000000;

    /// <summary>
    /// The parts of a heap's queue from its fill pointers, the end of each part in order (CFinalize in the runtime's
    /// gcpriv.h): with a pinned object heap, as since .NET 5, the parts are the pinned and the large object heap, then
    /// generations 2, 1 and 0, then the critical and other ready objects; before it, the same without the pinned part.
    /// The first part's start is not among the pointers, so it is left out, as ClrMD and SOS leave it out. Pointers out
    /// of order are not a queue the runtime keeps: none of its parts is given.
    /// </summary>
    internal static IReadOnlyList<(FinalizationQueuePart Part, ulong Start, ulong End)> PartsOf(IReadOnlyList<ulong> fill)
    {
        FinalizationQueuePart[] fromLast =
            [FinalizationQueuePart.Ready, FinalizationQueuePart.ReadyCritical, FinalizationQueuePart.Generation0, FinalizationQueuePart.Generation1, FinalizationQueuePart.Generation2, FinalizationQueuePart.LargeObjectHeap];
        int first = Math.Max(1, fill.Count - fromLast.Length);
        for (int i = 1; i < fill.Count; i++)
        {
            if (fill[i - 1] > fill[i])
            {
                return [];
            }
        }

        if (first >= fill.Count)
        {
            return [];
        }

        return [.. Enumerable.Range(first, fill.Count - first).Select(i => (fromLast[fill.Count - 1 - i], fill[i - 1], fill[i]))];
    }

    /// <summary>
    /// The order the finalizer thread takes ready objects in, by slot, 1 for the next: it takes the last slot of each
    /// heap's ready part first, heap after heap, and the critical parts only when every ready part is empty
    /// (CFinalize::GetNextFinalizableObject and GCHeap::GetNextFinalizableObject).
    /// </summary>
    internal static Dictionary<ulong, long> TakingOrder(IEnumerable<(FinalizationQueuePart Part, ulong Slot, int Heap)> ready)
    {
        long next = 1;
        Dictionary<ulong, long> order = [];
        foreach (var slot in ready.OrderBy(static s => s.Part == FinalizationQueuePart.ReadyCritical).ThenBy(static s => s.Heap).ThenByDescending(static s => s.Slot))
        {
            order[slot.Slot] = next++;
        }

        return order;
    }

    /// <summary>The report of these queues with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentException">A limit in <paramref name="options"/> is negative.</exception>
    public FinalizerQueueReport Report(FinalizerQueueOptions options)
    {
        FinalizerQueueOptions.Validate(options);
        var kept = _objects.Where(o => (!options.ReadyOnly || o.Ready) && (options.Type is null || string.Equals(o.Type, options.Type, StringComparison.Ordinal))).ToList();
        ListPage page = ListPage.Of(kept.Count, options.Skip, options.Top);
        return new FinalizerQueueReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = _dump,
            Status = RetainedAnalysis.StatusOf(_dump, _reason),
            ReasonCode = _reason,
            FinalizerThread = _finalizer,
            Ready = _ready,
            Registered = _objects.Count - _ready,
            Types =
            [
                .. _objects.GroupBy(o => o.Type, StringComparer.Ordinal)
                    .Select(g => new FinalizableType(g.Key, g.LongCount(o => o.Ready), g.LongCount(o => !o.Ready), g.Sum(o => (long)o.Size)))
                    .OrderByDescending(t => t.Ready + t.Registered).ThenBy(t => t.Type, StringComparer.Ordinal),
            ],
            Objects = _heap is null ? null : new FinalizableObjectList(page.Total, page.Skip, page.Truncated, [.. kept.GetRange(page.Skip, page.Count).Select(Describe)]),
            Queues = _queues,
        };
    }

    private FinalizableObject Describe(Entry o) => new()
    {
        Address = Hex.Address(o.Address),
        Type = o.Type,
        Size = checked((long)o.Size),
        Generation = _heap!.GetSegmentByAddress(o.Address) is { } segment ? ObjectReader.Generation(segment, o.Address) : null,
        Ready = o.Ready,
        Part = o.Part,
        Slot = Hex.Address(o.Slot),
        Heap = o.Heap,
        FinalizerSuppressed = o.Suppressed,
        Order = o.Order,
    };
}
