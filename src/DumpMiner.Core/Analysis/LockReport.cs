// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The locks that threads of a dump wait for, who holds each and who waits for it, as <c>dumpminer locks --json</c>
/// writes it. Monitors (the C# <c>lock</c> statement) and <c>System.Threading.Lock</c>; events, semaphores, tasks and
/// reader-writer locks record no owner and are not listed.
/// </summary>
public sealed record LockReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the locks were read and every runtime in the dump was opened; partial when they were read but
    /// another runtime could not be opened, or a damaged dump lost what some threads run or wait for; failed when they
    /// could not be read, with <see cref="ReasonCode"/> saying why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>
    /// Why the locks were not read: <c>no-runtime</c>, or <c>heap-not-in-dump</c> when the dump lacks the objects a lock
    /// and its owner are read from; or <c>dump-damaged</c> when they were read, but a thread that waits for one can be
    /// missing; null when they were read.
    /// </summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>
    /// Number of live managed threads blocked acquiring a lock: the waiters of every lock, and <see cref="UnknownWaiters"/>;
    /// 0 when the locks were not read.
    /// </summary>
    public required int Waiting { get; init; }

    /// <summary>
    /// The locks that at least one thread waits for, by the lowest waiting managed thread ID: all of them or the page
    /// asked for; none when there are none or they were not read.
    /// </summary>
    public required LockEntryList Locks { get; init; }

    /// <summary>Threads blocked acquiring a lock that could not be identified from their stack, all of them on every page.</summary>
    public required IReadOnlyList<ThreadRef> UnknownWaiters { get; init; }

    /// <summary>Reads which lock each blocked thread of an open dump waits for, and who holds it, and lists every lock.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="cancellationToken">Cancels reading the stacks and locks.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static LockReport Read(DumpSession session, CancellationToken cancellationToken = default) => Read(session, new LockOptions(), cancellationToken);

    /// <summary>Reads which lock each blocked thread of an open dump waits for, and who holds it.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">Which locks to list.</param>
    /// <param name="cancellationToken">Cancels reading the stacks and locks.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static LockReport Read(DumpSession session, LockOptions options, CancellationToken cancellationToken = default)
    {
        LockOptions.Validate(options);
        return ReadAll(session, cancellationToken).PageOf(options);
    }

    /// <summary>Reads every lock of an open dump; <see cref="PageOf(LockOptions)"/> then lists them a page at a time.</summary>
    internal static LockReport ReadAll(DumpSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        OutcomeReason? shortfall = RetainedAnalysis.Shortfall(session);
        ThreadStacks? stacks = shortfall is null && session.Runtime is { } read ? new ThreadStacks(read, session.Dac, cancellationToken, hasHeap: true) : null;
        LockTable? table = stacks is null ? null : new LockTable(session.Runtime!, session.Dac, stacks.Activities, cancellationToken);
        shortfall ??= table!.MissesWaits(stacks!) ? OutcomeReason.DumpDamaged : null;
        SyncBlockTable? syncBlocks = table is null ? null : SyncBlockTable.Read(session);
        LockEntry[] locks = [.. table?.Locks.Select(l => l.ToEntry() with { State = LockState.Of(session.Runtime!, syncBlocks!, l) }) ?? []];
        ThreadRef[] unknown = [.. table?.UnknownWaiters.Select(ClrMapping.Thread) ?? []];
        return new LockReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = RetainedAnalysis.StatusOf(dump, shortfall),
            ReasonCode = shortfall,
            Waiting = locks.Sum(l => l.Waiters.Count) + unknown.Length,
            Locks = new LockEntryList(locks.Length, 0, false, locks),
            UnknownWaiters = unknown,
        };
    }

    /// <summary>The page of this report's locks that <paramref name="options"/> select; this report must list every lock.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is negative.</exception>
    internal LockReport PageOf(LockOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        (List<LockEntry> locks, ListPage page) = ListPage.Take(Locks.Items, options.Skip, options.Top);
        return this with { Locks = new LockEntryList(page.Total, page.Skip, page.Truncated, locks) };
    }
}

/// <summary>Locks that threads wait for.</summary>
/// <param name="Total">Number of locks that at least one thread waits for.</param>
/// <param name="Skip">Number of locks before the first one listed; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether locks follow those listed.</param>
/// <param name="Items">The locks listed.</param>
public sealed record LockEntryList(int Total, int Skip, bool Truncated, IReadOnlyList<LockEntry> Items);

/// <summary>Which locks a <see cref="LockReport"/> lists.</summary>
public sealed record LockOptions
{
    /// <summary>Number of locks to leave out first, in the report's order.</summary>
    public int Skip { get; init; }

    /// <summary>Most locks listed; 0 for all.</summary>
    public int Top { get; init; }

    internal static void Validate(LockOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
    }
}

/// <summary>Where and how the runtime keeps a lock's state, as SOS's <c>syncblk</c> shows it.</summary>
public sealed record LockState
{
    /// <summary>Where the state is kept.</summary>
    public required LockStorage Storage { get; init; }

    /// <summary>The index of the object's entry in the sync block table, for SOS's <c>syncblk &lt;index&gt;</c>; null without one.</summary>
    public required int? SyncBlockIndex { get; init; }

    /// <summary>The address of the runtime's <c>SyncBlock</c>; null without one, or when the data access library could not read it.</summary>
    public required string? SyncBlock { get; init; }

    /// <summary>
    /// <c>MonitorHeld</c> as SOS prints it: 1 while a thread holds the monitor, plus 2 for each waiting thread up to .NET
    /// 10; from .NET 11, where a <c>System.Threading.Lock</c> keeps the waiters, 1 or 0. Null without a sync block read
    /// through the data access library.
    /// </summary>
    public required int? MonitorHeld { get; init; }

    /// <summary>How many times the holder entered the lock without leaving it, as SOS prints <c>Recursion</c>: 1 when entered once; 0 when free.</summary>
    public required int Recursion { get; init; }

    /// <summary>
    /// Number of threads waiting to take the lock as the runtime counts them, from <see cref="MonitorHeld"/> up to .NET 10
    /// and from the <c>System.Threading.Lock</c>'s state after; null when it does not say. It can differ from the
    /// waiters found on stacks, which wait in a frame the runtime names.
    /// </summary>
    public required int? Waiting { get; init; }

    /// <summary>The runtime's native <c>Thread</c> object of the holder, as SOS prints it in <c>Owning Thread Info</c>; null when free or unknown.</summary>
    public required string? OwnerThreadObject { get; init; }

    /// <summary>
    /// The <c>System.Threading.Lock</c> behind a monitor (.NET 11, once the monitor needed more than the header); null
    /// when there is none, and for a lock that is itself a <c>System.Threading.Lock</c>.
    /// </summary>
    public required string? Lock { get; init; }

    internal static LockState? Of(ClrRuntime runtime, SyncBlockTable syncBlocks, ContendedLock contended)
    {
        if (!ObjectReport.TryParseAddress(contended.LockObject.Address, out ulong address))
        {
            return null;
        }

        if (syncBlocks.IndexOf.TryGetValue(address, out int index) && syncBlocks.Entries.FirstOrDefault(e => e.Index == index) is { } entry)
        {
            return new LockState
            {
                Storage = LockStorage.SyncBlock,
                SyncBlockIndex = index,
                SyncBlock = entry.SyncBlock,
                MonitorHeld = entry.MonitorHeld,
                Recursion = entry.Recursion,
                Waiting = entry.Waiting,
                OwnerThreadObject = entry.Owner?.ThreadObject,
                Lock = entry.Lock,
            };
        }

        if (ThreadingLockState.Read(runtime.Heap, address) is { } state)
        {
            return new LockState
            {
                Storage = LockStorage.LockObject,
                SyncBlockIndex = null,
                SyncBlock = null,
                MonitorHeld = null,
                Recursion = state.Recursion,
                Waiting = state.Waiters,
                OwnerThreadObject = state.Owner(runtime) is { } owner ? Hex.Address(owner.Address) : null,
                Lock = null,
            };
        }

        ThinLockLayout layout = ObjectHeaders.ThinLockLayoutOf(runtime.ClrInfo);
        if (runtime.DataTarget.DataReader.Read(address - sizeof(uint), out uint header) && ObjectHeaders.Decode(header, layout).Content == HeaderContent.ThinLock)
        {
            (int threadId, int acquisitions) = ObjectHeaders.ThinLockOf(header, layout);
            ClrThread? owner = runtime.Threads.FirstOrDefault(t => t.IsAlive && t.ManagedThreadId == threadId);
            return new LockState
            {
                Storage = LockStorage.ThinLock,
                SyncBlockIndex = null,
                SyncBlock = null,
                MonitorHeld = null,
                Recursion = acquisitions,
                Waiting = null,
                OwnerThreadObject = owner is null ? null : Hex.Address(owner.Address),
                Lock = null,
            };
        }

        return null;
    }
}

/// <summary>Where the runtime keeps a lock's state. New places may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<LockStorage>))]
public enum LockStorage
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// The object's header, which holds the holder's managed thread ID and recursion while no thread waits (a thin lock,
    /// which SOS's <c>dumpheap -thinlock</c> lists).
    /// </summary>
    ThinLock,

    /// <summary>The object's sync block, which SOS's <c>syncblk</c> lists, and from .NET 11 the <c>System.Threading.Lock</c> it points to.</summary>
    SyncBlock,

    /// <summary>A <c>System.Threading.Lock</c> used directly, which keeps its own state and has no sync block.</summary>
    LockObject,
}
