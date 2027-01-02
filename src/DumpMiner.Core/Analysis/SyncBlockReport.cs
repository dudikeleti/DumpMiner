// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Every entry of the runtime's sync block table, as <c>dumpminer sync-blocks --json</c> writes it and SOS's
/// <c>syncblk -all</c> prints it: the objects that have a sync block, which holds a monitor that was entered under
/// contention or waited on, a hash code, or interop data, and for each the thread that holds its monitor. Monitors held
/// without contention stay in the object's header (a thin lock) and have no entry; <c>object</c> shows them.
/// </summary>
public sealed record SyncBlockReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the table was read and every runtime in the dump was opened; partial when it was read but another
    /// runtime could not be opened, or a damaged dump lacks some of its entries; failed when it was not read.
    /// <see cref="ReasonCode"/> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>
    /// Why the table was not read: <c>no-runtime</c>, or <c>heap-not-in-dump</c> when the dump lacks the objects the
    /// entries belong to; <c>dump-damaged</c> when it was read without entries whose memory the dump lost; null otherwise.
    /// </summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>What the table was read through; null when it was not read.</summary>
    public required SyncBlockSource? Source { get; init; }

    /// <summary>Number of entries in the table, free ones included, as SOS's <c>syncblk</c> counts them in <c>Total</c>.</summary>
    public required int Total { get; init; }

    /// <summary>Entries whose object was collected and that wait to be reused, as SOS counts them in <c>Free</c>.</summary>
    public required int Free { get; init; }

    /// <summary>Entries whose monitor a thread holds.</summary>
    public required int Held { get; init; }

    /// <summary>Whether only entries whose monitor a thread holds are listed, as SOS's <c>syncblk</c> without <c>-all</c>.</summary>
    public required bool HeldOnly { get; init; }

    /// <summary>The entries listed, by index; null when the table was not read.</summary>
    public required SyncBlockEntries? Entries { get; init; }

    /// <summary>Reads the sync block table of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">Which entries to list.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    public static SyncBlockReport Read(DumpSession session, SyncBlockOptions options) => SyncBlockTable.Read(session).Report(options);
}

/// <summary>Entries of the sync block table, by index.</summary>
/// <param name="Total">Number of entries that pass the filter.</param>
/// <param name="Skip">Number of entries before <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether entries follow <see cref="Items"/>.</param>
/// <param name="Items">The entries.</param>
public sealed record SyncBlockEntries(int Total, int Skip, bool Truncated, IReadOnlyList<SyncBlockEntry> Items);

/// <summary>One entry of the sync block table.</summary>
public sealed record SyncBlockEntry
{
    /// <summary>Its index in the table, from 1, as the header of its object holds it.</summary>
    public required int Index { get; init; }

    /// <summary>The address of the runtime's <c>SyncBlock</c>; null when the table was not read through the data access library.</summary>
    public required string? SyncBlock { get; init; }

    /// <summary>Whether the entry is free: its object was collected, and the index waits to be reused.</summary>
    public required bool Free { get; init; }

    /// <summary>The object it belongs to; null when it is free.</summary>
    public required ObjectRef? Target { get; init; }

    /// <summary>
    /// The monitor's state as SOS prints it in <c>MonitorHeld</c>: 1 while a thread holds it, plus 2 for each thread
    /// waiting to take it up to .NET 10; from .NET 11, where a <see cref="Lock"/> keeps the waiters, 1 or 0. Null when the
    /// table was not read through the data access library.
    /// </summary>
    public required int? MonitorHeld { get; init; }

    /// <summary>Whether a thread holds the monitor.</summary>
    public required bool Held { get; init; }

    /// <summary>How many times the holder entered the monitor without leaving it, as SOS prints it; 0 when no thread holds it.</summary>
    public required int Recursion { get; init; }

    /// <summary>
    /// Number of threads waiting to take the monitor: from <see cref="MonitorHeld"/> up to .NET 10; from .NET 11, where a
    /// waiting thread waits on <see cref="Lock"/>, from its state, and 0 when the sync block has none. Null when neither
    /// says.
    /// </summary>
    public required int? Waiting { get; init; }

    /// <summary>The thread that holds the monitor; null when none does.</summary>
    public required SyncBlockOwner? Owner { get; init; }

    /// <summary>
    /// Number of threads in <c>Monitor.Wait</c> on the object, waiting to be pulsed: read from the sync block on .NET 8
    /// to 10, from the condition of <see cref="Lock"/> on .NET 11, and from ClrMD where neither applies. Null when the
    /// dump does not say: the data access library's own count reads 1,000 whenever a thread waits.
    /// </summary>
    public required int? Pulsable { get; init; }

    /// <summary>
    /// The threads in <c>Monitor.Wait</c> on the object, as the sync block lists them (.NET 8 to 10); null when the dump
    /// names no such threads: on other runtimes, a waiting thread is counted in <see cref="Pulsable"/> only.
    /// Null also in a document older than version 1.1, which lacks it.
    /// </summary>
    public IReadOnlyList<SyncBlockOwner>? PulsableThreads { get; init; }

    /// <summary>
    /// The object's hash code, as <c>RuntimeHelpers.GetHashCode</c> returns it, when the sync block holds one; null when it
    /// holds none or <see cref="HashCodeKnown"/> is false.
    /// Null also in a document older than version 1.1, which lacks it.
    /// </summary>
    public int? HashCode { get; init; }

    /// <summary>
    /// Whether DumpMiner can tell if the sync block holds a hash code: on .NET 11 and later, whose runtime publishes the
    /// layout of a sync block, and on 64-bit .NET 8 to 10; not on .NET Framework, earlier .NET, or 32-bit .NET 8 to 10.
    /// Null only in a document older than version 1.1, which lacks it.
    /// </summary>
    public bool? HashCodeKnown { get; init; }

    /// <summary>
    /// The <c>System.Threading.Lock</c> that implements the monitor, from .NET 11 once the monitor needed more than the
    /// header; null when there is none or the runtime does not describe it.
    /// </summary>
    public required string? Lock { get; init; }

    /// <summary>The interop data it holds; null when the table does not say.</summary>
    public required SyncBlockInterop? Interop { get; init; }
}

/// <summary>The thread that holds a monitor.</summary>
/// <param name="ThreadObject">The runtime's native <c>Thread</c> object, as SOS prints it in <c>Owning Thread Info</c>.</param>
/// <param name="Thread">The thread, with its managed and OS thread IDs; null when no live thread of the dump is at that address.</param>
public sealed record SyncBlockOwner(string ThreadObject, ThreadRef? Thread);

/// <summary>The COM interop data a sync block holds.</summary>
/// <param name="ComCallableWrapper">A COM callable wrapper: COM code holds the object.</param>
/// <param name="RuntimeCallableWrapper">A runtime callable wrapper: the object stands for a COM object.</param>
/// <param name="ClassFactory">A COM class factory.</param>
public sealed record SyncBlockInterop(bool ComCallableWrapper, bool RuntimeCallableWrapper, bool ClassFactory);

/// <summary>What a sync block table was read through. New sources may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<SyncBlockSource>))]
public enum SyncBlockSource
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The runtime's data access library, as SOS reads it: every column.</summary>
    DataAccessLibrary,

    /// <summary>The runtime's data descriptor (.NET 11 and later): no <c>SyncBlock</c> address, <c>MonitorHeld</c> or interop data.</summary>
    DataDescriptor,

    /// <summary>ClrMD's list, which leaves out free entries, the <c>SyncBlock</c> address and <c>MonitorHeld</c>.</summary>
    ClrMD,
}

/// <summary>Which entries a <see cref="SyncBlockReport"/> lists.</summary>
public sealed record SyncBlockOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 100;

    /// <summary>Whether to list only entries whose monitor a thread holds, as SOS's <c>syncblk</c> without <c>-all</c>.</summary>
    public bool HeldOnly { get; init; }

    /// <summary>Number of entries to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most entries listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(SyncBlockOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
    }
}

/// <summary>
/// The sync block table of a dump, read once: through the data access library as SOS reads it, or, when that fails,
/// through the runtime's data descriptor (.NET 11) or ClrMD. An engine keeps it while its dump is open.
/// </summary>
public sealed class SyncBlockTable
{
    private readonly SyncBlockEntry[] _entries;

    private SyncBlockTable(DumpSummary dump, OutcomeReason? reason, SyncBlockSource? source, IEnumerable<(SyncBlockEntry Entry, ulong Object)> entries)
    {
        Dump = dump;
        Reason = reason;
        Source = source;
        List<SyncBlockEntry> all = [];
        foreach ((SyncBlockEntry entry, ulong obj) in entries)
        {
            all.Add(entry);
            if (!entry.Free && obj != 0)
            {
                IndexOf.TryAdd(obj, entry.Index);
                ObjectAt.TryAdd(entry.Index, obj);
            }
        }

        _entries = [.. all];
    }

    /// <summary>What the table was read through; null when it was not read.</summary>
    internal SyncBlockSource? Source { get; }

    /// <summary>The index of the entry of each object that has one.</summary>
    internal Dictionary<ulong, int> IndexOf { get; } = [];

    /// <summary>The object of each entry that is not free.</summary>
    internal Dictionary<int, ulong> ObjectAt { get; } = [];

    private DumpSummary Dump { get; }

    private OutcomeReason? Reason { get; }

    private DacSyncBlocks? Library { get; init; }

    /// <summary>Whether a damaged dump lacks the entry at <paramref name="index"/>, so that nothing is known of its object.</summary>
    internal bool Lacks(int index) => Library is { } read && (read.LacksCount || read.Lost.Contains((uint)index));

    /// <summary>Every entry, by index; empty when the table was not read.</summary>
    internal IReadOnlyList<SyncBlockEntry> Entries => _entries;

    /// <summary>Reads the sync block table of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    public static SyncBlockTable Read(DumpSession session) => Read(session, throughLibrary: true);

    /// <summary>
    /// Reads the sync block table of an open dump, through the data access library only when
    /// <paramref name="throughLibrary"/>: the data descriptor is what is left where the library answers no sync block.
    /// </summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="throughLibrary">Whether to ask the data access library first.</param>
    internal static SyncBlockTable Read(DumpSession session, bool throughLibrary)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new(dump, shortfall, null, []);
        }

        ClrRuntime runtime = session.Runtime!;
        Dictionary<ulong, ClrThread> threads = LiveThreads(runtime);
        Dictionary<uint, SyncTableEntry> described = (SyncTable.TryRead(runtime) ?? []).ToDictionary(static e => e.Index);
        if (throughLibrary && SyncTable.FromLibrary(runtime, session.Dac) is { } read)
        {
            return new(
                dump,
                read.IsDamaged ? OutcomeReason.DumpDamaged : null,
                SyncBlockSource.DataAccessLibrary,
                read.Entries.Select(b => (FromLibrary(runtime, threads, b, described.GetValueOrDefault(b.Index)), b.Free ? 0 : b.Object)))
            {
                Library = read,
            };
        }

        if (SyncTable.TryRead(runtime) is { } descriptor)
        {
            return new(dump, null, SyncBlockSource.DataDescriptor, descriptor.Select(e => (FromDescriptor(runtime, e), e.Object)));
        }

        return new(dump, null, SyncBlockSource.ClrMD, runtime.Heap.EnumerateSyncBlocks().OrderBy(static b => b.Index).Select(b => (FromClrMD(runtime.Heap, threads, b), b.Object)));
    }

    /// <summary>
    /// The entry at <paramref name="index"/>, read as <see cref="Read(DumpSession)"/> reads every entry, without reading
    /// the others; null when the table has no entry there or cannot be read.
    /// </summary>
    /// <param name="session">The open dump, whose heap is in the dump; it stays open.</param>
    /// <param name="index">The index, as an object's header holds it.</param>
    internal static SyncBlockEntry? EntryAt(DumpSession session, uint index)
    {
        ClrRuntime runtime = session.Runtime!;
        SyncBlockState? described = SyncTable.TryReadEntry(runtime, index);
        SyncTableEntry? entry = described is { } state ? new SyncTableEntry(state.Object, state.LockObject, index, state.ThinLock, state.HashCode) : null;
        if (session.Dac?.SyncBlock(index) is { } block)
        {
            return FromLibrary(runtime, LiveThreads(runtime), block, entry ?? default);
        }

        if (entry is { } fromDescriptor)
        {
            return FromDescriptor(runtime, fromDescriptor);
        }

        return runtime.Heap.EnumerateSyncBlocks().FirstOrDefault(b => b.Index == index) is { } found ? FromClrMD(runtime.Heap, LiveThreads(runtime), found) : null;
    }

    /// <summary>The report of this table with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    public SyncBlockReport Report(SyncBlockOptions options)
    {
        SyncBlockOptions.Validate(options);
        SyncBlockEntry[] matching = options.HeldOnly ? [.. _entries.Where(static e => e.Held)] : _entries;
        int skip = Math.Min(options.Skip, matching.Length);
        int count = options.Top == 0 ? matching.Length - skip : Math.Min(options.Top, matching.Length - skip);
        return new SyncBlockReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = Dump,
            Status = RetainedAnalysis.StatusOf(Dump, Reason),
            ReasonCode = Reason,
            Source = Source,
            Total = _entries.Length,
            Free = _entries.Count(static e => e.Free),
            Held = _entries.Count(static e => e.Held),
            HeldOnly = options.HeldOnly,
            Entries = Source is null ? null : new SyncBlockEntries(matching.Length, skip, skip + count < matching.Length, matching[skip..(skip + count)]),
        };
    }

    /// <summary>
    /// An entry as the data access library reads it, with what it leaves out: the hash code and the threads in
    /// <c>Monitor.Wait</c>, from the sync block's memory up to .NET 10 and from the data descriptor and the monitor's
    /// <c>System.Threading.Lock</c> from .NET 11 (<paramref name="described"/>, default when the runtime has no descriptor).
    /// </summary>
    private static SyncBlockEntry FromLibrary(ClrRuntime runtime, Dictionary<ulong, ClrThread> threads, DacSyncBlock block, SyncTableEntry described)
    {
        ClrHeap heap = runtime.Heap;
        ulong lockObject = described.LockObject;
        bool held = !block.Free && block.MonitorHeld != 0 && block.HoldingThread != 0;
        SyncBlockMemory? memory = block.Free ? null : SyncBlockMemory.Read(runtime, block.Address, block.Index);
        uint? hashCode = block.Free ? 0 : memory?.HashCode ?? described.HashCode;
        return new SyncBlockEntry
        {
            Index = (int)block.Index,
            SyncBlock = Hex.Address(block.Address),
            Free = block.Free,
            Target = block.Free ? null : Reference(heap, block.Object),
            MonitorHeld = (int)Math.Min(block.MonitorHeld, int.MaxValue),
            Held = held,
            Recursion = held ? (int)Math.Min(block.Recursion, int.MaxValue) : 0,
            Waiting = block.Free ? 0 : lockObject != 0 ? ThreadingLockState.Read(heap, lockObject)?.Waiters : (int)(block.MonitorHeld >> 1),
            Owner = held ? Owner(threads, block.HoldingThread) : null,
            Pulsable = block.Free ? 0
                : memory?.WaitingThreads is { } waitingThreads ? waitingThreads.Count
                : lockObject != 0 ? ThreadingLockState.MonitorWaiters(heap, lockObject)
                : block.Waiters == 0 ? 0 : null,
            PulsableThreads = block.Free ? [] : memory?.WaitingThreads?.Select(t => Owner(threads, t)).ToArray(),
            HashCode = hashCode is uint hash and not 0 ? (int)hash : null,
            HashCodeKnown = hashCode is not null,
            Lock = lockObject == 0 ? null : Hex.Address(lockObject),
            Interop = new SyncBlockInterop((block.ComFlags & 1) != 0, (block.ComFlags & 2) != 0, (block.ComFlags & 4) != 0),
        };
    }

    private static SyncBlockEntry FromDescriptor(ClrRuntime runtime, SyncTableEntry entry)
    {
        // A thread that waits to take a monitor waits on its Lock, which the sync block makes first: a sync block without
        // one has no waiters. Until it has one (made when a thread waits or the holder leaves), it keeps the thin lock of
        // the thread that held the monitor when the sync block was made, which the data access library reads too.
        bool held = false;
        int recursion = 0;
        int? waiting = 0;
        ClrThread? thread = null;
        if (entry.LockObject != 0)
        {
            ThreadingLockState? state = ThreadingLockState.Read(runtime.Heap, entry.LockObject);
            (held, recursion, waiting, thread) = (state is { Held: true }, state?.Recursion ?? 0, state?.Waiters, state?.Owner(runtime));
        }
        else if (entry.ThinLock is { } thin && ObjectHeaders.ThinLockOf(thin, ObjectHeaders.ThinLockLayoutOf(runtime.ClrInfo)) is { ThreadId: > 0 } owner)
        {
            (held, recursion) = (true, owner.Acquisitions);
            thread = runtime.Threads.FirstOrDefault(t => t.IsAlive && t.ManagedThreadId == owner.ThreadId);
        }

        return new SyncBlockEntry
        {
            Index = (int)entry.Index,
            SyncBlock = null,
            Free = false,
            Target = Reference(runtime.Heap, entry.Object),
            MonitorHeld = null,
            Held = held,
            Recursion = recursion,
            Waiting = waiting,
            Owner = thread is null ? null : new SyncBlockOwner(Hex.Address(thread.Address), ClrMapping.Thread(thread)),
            Pulsable = entry.LockObject == 0 ? 0 : ThreadingLockState.MonitorWaiters(runtime.Heap, entry.LockObject),
            PulsableThreads = null,
            HashCode = entry.HashCode is uint hash and not 0 ? (int)hash : null,
            HashCodeKnown = entry.HashCode is not null,
            Lock = entry.LockObject == 0 ? null : Hex.Address(entry.LockObject),
            Interop = null,
        };
    }

    private static SyncBlockEntry FromClrMD(ClrHeap heap, Dictionary<ulong, ClrThread> threads, SyncBlock block)
    {
        bool held = block.IsMonitorHeld && block.HoldingThreadAddress != 0;
        return new SyncBlockEntry
        {
            Index = block.Index,
            SyncBlock = null,
            Free = false,
            Target = Reference(heap, block.Object),
            MonitorHeld = null,
            Held = held,
            Recursion = held ? block.RecursionCount : 0,
            Waiting = null,
            Owner = held ? Owner(threads, block.HoldingThreadAddress) : null,
            Pulsable = block.WaitingThreadCount == 0 ? 0 : null,
            PulsableThreads = null,
            HashCode = null,
            HashCodeKnown = false,
            Lock = null,
            Interop = new SyncBlockInterop(block.IsComCallWrapper, block.IsRuntimeCallWrapper, block.IsComClassFactory),
        };
    }

    /// <summary>The live threads of the runtime by the address of their runtime <c>Thread</c> object, the first of any two at one address.</summary>
    private static Dictionary<ulong, ClrThread> LiveThreads(ClrRuntime runtime)
    {
        Dictionary<ulong, ClrThread> threads = [];
        foreach (ClrThread thread in runtime.Threads.Where(static t => t.IsAlive))
        {
            threads.TryAdd(thread.Address, thread);
        }

        return threads;
    }

    private static ObjectRef Reference(ClrHeap heap, ulong address) =>
        new() { Address = Hex.Address(address), Type = heap.GetObjectType(address)?.DisplayName ?? HeapGraph.UnknownType };

    private static SyncBlockOwner Owner(Dictionary<ulong, ClrThread> threads, ulong threadObject) =>
        new(Hex.Address(threadObject), threads.TryGetValue(threadObject, out ClrThread? thread) ? ClrMapping.Thread(thread) : null);
}

/// <summary>
/// The state of a <c>System.Threading.Lock</c>, read as the runtime reads it: held while bit 0 of <c>_state</c> is set,
/// by the thread in <c>_owningThreadId</c>, entered <c>_recursionCount</c> extra times, with the threads waiting to take
/// it counted from bit 7 of <c>_state</c>.
/// </summary>
/// <param name="Held">Whether a thread holds it.</param>
/// <param name="OwnerId">
/// <c>_owningThreadId</c>: the owner's OS thread ID up to .NET 10 (a <c>uint</c>, or a <c>ulong</c> on macOS), its
/// managed thread ID from .NET 11 (an <c>int</c>); 0 when no thread holds it. ClrMD reports OS thread IDs as 32-bit
/// values, so a <c>ulong</c> one is compared by its low 32 bits.
/// </param>
/// <param name="OwnerIsManagedId">Whether <paramref name="OwnerId"/> is a managed thread ID.</param>
/// <param name="Recursion">How many times the owner entered it without leaving it; 0 when no thread holds it.</param>
/// <param name="Waiters">Number of threads waiting to take it.</param>
internal readonly record struct ThreadingLockState(bool Held, ulong OwnerId, bool OwnerIsManagedId, int Recursion, int Waiters)
{
    private const string TypeName = "System.Threading.Lock";

    // Bits 0 to 6 of Lock._state are flags and the spinner count; the count of waiters starts at bit 7. The corpus pins
    // it: two threads deadlocked on two locks leave 129 (held, one waiter) in each, on .NET 10 and .NET 11 alike.
    private const int WaiterShift = 7;

    // Bounds the walk of a condition's waiters on a damaged dump.
    private const int MaxMonitorWaiters = 100_000;

    /// <summary>
    /// Whether a type is .NET's lock. A program that also runs on .NET 8 or an earlier version often brings a class of this
    /// name for it, whose lock is the monitor of an object.
    /// </summary>
    public static bool IsLock(ClrType? type) => type is { DisplayName: TypeName } && ClrMapping.IsCoreLibrary(ClrMapping.FileName(type.Module.Name));

    /// <summary>The state of the lock at <paramref name="address"/>; null when no <c>System.Threading.Lock</c> is there.</summary>
    public static ThreadingLockState? Read(ClrHeap heap, ulong address)
    {
        if (heap.GetObjectType(address) is not { } type || !IsLock(type) || type.GetFieldByName("_state") is not { } stateField)
        {
            return null;
        }

        uint state = stateField.Read<uint>(address, interior: false);
        bool held = (state & 1) != 0;
        (ulong owner, bool managed) = type.GetFieldByName("_owningThreadId") switch
        {
            { ElementType: ClrElementType.Int32 } field => ((ulong)(uint)field.Read<int>(address, interior: false), true),
            { ElementType: ClrElementType.UInt32 } field => (field.Read<uint>(address, interior: false), false),
            { ElementType: ClrElementType.UInt64 } field => (field.Read<ulong>(address, interior: false), false),
            _ => (0UL, false),
        };
        uint recursion = type.GetFieldByName("_recursionCount") is { } recursionField ? recursionField.Read<uint>(address, interior: false) : 0;
        return new(held, owner, managed, held ? (int)Math.Min(recursion + 1L, int.MaxValue) : 0, (int)(state >> WaiterShift));
    }

    /// <summary>
    /// Number of threads in <c>Monitor.Wait</c> on the object whose monitor the lock at <paramref name="address"/>
    /// implements (.NET 11): the waiters of the <c>Condition</c> the lock keeps in <c>_waitEventOrCondition</c> once a thread
    /// waits, 0 when it keeps none. Null when no <c>System.Threading.Lock</c> is there or the list cannot be read.
    /// </summary>
    public static int? MonitorWaiters(ClrHeap heap, ulong address)
    {
        if (heap.GetObjectType(address) is not { } type || !IsLock(type) || type.GetFieldByName("_waitEventOrCondition") is not { } field)
        {
            return null;
        }

        ulong condition = field.ReadObject(address, interior: false).Address;
        if (condition == 0 || heap.GetObjectType(condition) is not { DisplayName: "System.Threading.Condition" } conditionType)
        {
            return 0;
        }

        if (conditionType.GetFieldByName("_waitersHead") is not { } head)
        {
            return null;
        }

        int count = 0;
        ClrObject waiter = head.ReadObject(condition, interior: false);
        while (waiter.IsValid && count < MaxMonitorWaiters)
        {
            count++;
            waiter = waiter.Type?.GetFieldByName("next")?.ReadObject(waiter.Address, interior: false) ?? default;
        }

        return count < MaxMonitorWaiters ? count : null;
    }

    /// <summary>The live thread that holds the lock; null when none does or no live thread has its ID.</summary>
    public ClrThread? Owner(ClrRuntime runtime)
    {
        (ulong id, bool managed) = (OwnerId, OwnerIsManagedId);
        return !Held || id == 0 ? null : runtime.Threads.FirstOrDefault(t => t.IsAlive && (managed ? (uint)t.ManagedThreadId == id : t.OSThreadId == unchecked((uint)id)));
    }
}
