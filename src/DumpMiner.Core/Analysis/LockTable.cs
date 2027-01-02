// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>A lock that at least one thread waits for.</summary>
internal sealed class ContendedLock(ulong address, string? type, LockKind kind, ClrThread? owner, bool changesHands = false)
{
    /// <summary>What a sentence says for the type of a lock when the dump lacks it.</summary>
    public const string UnknownType = "an object whose type the dump lacks";

    private readonly List<ClrThread> _waiters = [];

    /// <summary>The locked object: the object a monitor belongs to, or the <c>System.Threading.Lock</c> used directly.</summary>
    public ObjectRef LockObject { get; } = new() { Address = Hex.Address(address), Type = type ?? "?" };

    /// <summary>The type of the locked object; null when a damaged dump lacks it.</summary>
    public string? Type { get; } = type;

    public LockKind Kind { get; } = kind;

    /// <summary>The thread that holds the lock; null when it is free or its owner is not a live thread.</summary>
    public ClrThread? Owner { get; } = owner;

    /// <summary>Whether the lock names no owner although threads wait for it: one thread just released it and the next one has not taken it yet.</summary>
    public bool ChangesHands { get; } = changesHands;

    /// <summary>The threads blocked acquiring the lock, by managed thread ID.</summary>
    public IReadOnlyList<ClrThread> Waiters => _waiters;

    internal void Add(ClrThread waiter)
    {
        int index = _waiters.FindIndex(w => w.ManagedThreadId > waiter.ManagedThreadId);
        _waiters.Insert(index < 0 ? _waiters.Count : index, waiter);
    }

    public LockEntry ToEntry() => new()
    {
        LockObject = LockObject,
        Kind = Kind,
        Owner = Owner is null ? null : ClrMapping.Thread(Owner),
        Waiters = [.. _waiters.Select(ClrMapping.Thread)],
    };
}

/// <summary>Threads that wait for each other's locks in a cycle; <c>Locks[i]</c> is what <c>Threads[i]</c> waits for.</summary>
internal sealed record Deadlock(IReadOnlyList<ClrThread> Threads, IReadOnlyList<ContendedLock> Locks);

/// <summary>
/// Which lock each blocked thread waits for, and who holds it: monitors with a sync block (.NET 10 and earlier, and
/// .NET Framework), monitors backed by a <c>System.Threading.Lock</c> (.NET 11), and locks used directly. Built once
/// per analysis from the stacks; stack roots are read only for threads blocked acquiring a lock.
/// </summary>
internal sealed class LockTable
{
    private readonly ClrHeap _heap;
    private readonly Func<ClrThread, IEnumerable<ClrStackRoot>> _stackRoots;
    private readonly Dictionary<ulong, ClrThread> _byAddress = [];
    private readonly Dictionary<int, ClrThread> _byManagedId = [];
    private readonly Dictionary<uint, ClrThread> _byOSId = [];
    private readonly Dictionary<ulong, ClrThread> _monitorOwners = [];
    private readonly Dictionary<ulong, ulong> _monitorOfLock = [];
    private readonly HashSet<ulong> _monitorsWithLock = [];
    private readonly bool _lacksSyncBlocks;
    private readonly Dictionary<ulong, ContendedLock> _locks = [];
    private readonly Dictionary<ulong, ContendedLock> _waitedBy = [];

    internal LockTable(ClrRuntime runtime, DacProcess? dac, IEnumerable<ThreadActivity> activities, CancellationToken cancellationToken)
        : this(runtime, dac, activities, static thread => ThreadWalk.Roots(thread), cancellationToken)
    {
    }

    /// <summary>Reads a thread's stack roots with <paramref name="stackRoots"/>, so that tests can leave them out as ClrMD can.</summary>
    internal LockTable(ClrRuntime runtime, DacProcess? dac, IEnumerable<ThreadActivity> activities, Func<ClrThread, IEnumerable<ClrStackRoot>> stackRoots, CancellationToken cancellationToken)
    {
        _heap = runtime.Heap;
        _stackRoots = stackRoots;
        foreach (ClrThread thread in runtime.Threads.Where(t => t.IsAlive))
        {
            _byAddress.TryAdd(thread.Address, thread);
            _byManagedId.TryAdd(thread.ManagedThreadId, thread);
            if (thread.OSThreadId != 0)
            {
                _byOSId.TryAdd(thread.OSThreadId, thread);
            }
        }

        // ClrMD ends its list at the first sync block that a damaged dump lacks.
        DacSyncBlocks? blocks = SyncTable.FromLibrary(runtime, dac);
        _lacksSyncBlocks = blocks is { IsDamaged: true };
        IEnumerable<(ulong Object, ulong Thread)> held = blocks is null
            ? _heap.EnumerateSyncBlocks().Where(static b => b.IsMonitorHeld).Select(static b => (b.Object, b.HoldingThreadAddress))
            : blocks.Entries.Where(static b => !b.Free && b.MonitorHeld != 0).Select(static b => (b.Object, b.HoldingThread));
        foreach ((ulong obj, ulong thread) in held)
        {
            if (_byAddress.TryGetValue(thread, out ClrThread? owner))
            {
                _monitorOwners.TryAdd(obj, owner);
            }
        }

        foreach (SyncTableEntry entry in SyncTable.TryRead(runtime) ?? [])
        {
            if (entry.LockObject != 0 && _monitorOfLock.TryAdd(entry.LockObject, entry.Object))
            {
                _monitorsWithLock.Add(entry.Object);
            }
        }

        List<ClrThread> unknown = [];
        foreach (ThreadActivity activity in activities)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (activity.Blocking != Blocking.Lock)
            {
                continue;
            }

            if (FindWaitedLock(activity, out bool lost) is not { } candidate)
            {
                unknown.Add(activity.Thread);
                LostLocks += _lacksSyncBlocks || (lost && runtime.DataTarget.DataReader.TargetPlatform != OSPlatform.Windows) ? 1 : 0;
                continue;
            }

            ContendedLock waited = Register(candidate);
            waited.Add(activity.Thread);
            _waitedBy.Add(activity.Thread.Address, waited);
        }

        UnknownWaiters = unknown;
        Locks = [.. _locks.Values.OrderBy(l => l.Waiters[0].ManagedThreadId)];
        Deadlocks = FindDeadlocks();
    }

    /// <summary>Locks that threads wait for, by the lowest waiting thread ID.</summary>
    public IReadOnlyList<ContendedLock> Locks { get; }

    /// <summary>Cycles of threads that each wait for a lock the next one holds, by the lowest thread ID in the cycle.</summary>
    public IReadOnlyList<Deadlock> Deadlocks { get; }

    /// <summary>Threads blocked acquiring a lock that could not be identified from their stack.</summary>
    public IReadOnlyList<ClrThread> UnknownWaiters { get; }

    /// <summary>
    /// How many of <see cref="UnknownWaiters"/> wait for a lock that a damaged dump lost: it lacks some of the sync blocks, which
    /// tell who holds a monitor, the runtime reports no reference from their stacks, or the blocking call refers to an object
    /// whose type cannot be read. Only the first is told on Windows, where a whole heap dump can lack what tells the references
    /// of a frame.
    /// </summary>
    internal int LostLocks { get; }

    /// <summary>
    /// Whether threads that wait for a lock can be missing: a damaged dump lost some of the threads whose
    /// <paramref name="stacks"/> these are, what they run, their lock, or the fields of locks. Without the file of a method
    /// on the stacks no lock counts as lost, since the file can be what tells the references.
    /// </summary>
    internal bool MissesWaits(ThreadStacks stacks) =>
        stacks.LostThreads > 0 || stacks.LostStacks > 0 || (LostLocks > 0 && (_lacksSyncBlocks || stacks.FilesOfNames.Count == 0)) || BasicTypeTable.LacksLibrary(_heap.Runtime);

    /// <summary>The lock a thread waits for; null when it waits for none or the lock could not be identified.</summary>
    public ContendedLock? WaitedBy(ClrThread thread) => _waitedBy.GetValueOrDefault(thread.Address);

    /// <summary>
    /// The lock a thread waits for, from its stack roots or, when ClrMD reports no root in the calling frame, from its
    /// stack memory. <paramref name="lost"/> tells whether the dump lost it (see <see cref="LostLocks"/>).
    /// </summary>
    private Candidate? FindWaitedLock(ThreadActivity activity, out bool lost) =>
        FromStackRoots(activity, out bool callerRooted, out lost) ?? (callerRooted ? null : FromStackMemory(activity));

    /// <summary>The lock the stack roots name for a blocked thread, for tests that check the stack memory against them.</summary>
    internal string? LockInStackRoots(ThreadActivity activity) => FromStackRoots(activity, out _, out _) is { } candidate ? Hex.Address(candidate.Key) : null;

    /// <summary>
    /// The first lock among the stack roots of the blocking call's frames, or, when those hold none, the only lock held
    /// by another thread among the roots of the calling frame. A held monitor is known by its address, also when its type
    /// cannot be read. <paramref name="callerRooted"/> tells whether ClrMD reported any root in the calling frame.
    /// </summary>
    private Candidate? FromStackRoots(ThreadActivity activity, out bool callerRooted, out bool lost)
    {
        var frameIndex = new Dictionary<ulong, int>();
        for (int i = 0; i < activity.Frames.Count; i++)
        {
            frameIndex.TryAdd(activity.Frames[i].StackPointer, i);
        }

        int callerIndex = activity.CallerIndex;
        HashSet<ulong> seen = [];
        Candidate? fromCaller = null;
        bool ambiguous = false;
        callerRooted = false;
        bool rooted = false;
        bool unreadable = false;
        foreach (ClrStackRoot root in _stackRoots(activity.Thread))
        {
            rooted = true;
            if (root.StackFrame is not { } frame || !frameIndex.TryGetValue(frame.StackPointer, out int index) || (callerIndex >= 0 && index > callerIndex))
            {
                continue;
            }

            callerRooted |= index == callerIndex;
            bool blocks = callerIndex < 0 || index < callerIndex;
            ClrObject obj = root.Object;
            if (obj.Address == 0 || !seen.Add(obj.Address))
            {
                continue;
            }

            if (Probe(obj) is not { } candidate)
            {
                unreadable |= blocks && obj.Type is null && !root.IsInterior && _heap.GetSegmentByAddress(obj.Address) is not null;
                continue;
            }

            if (candidate.Owner?.Address == activity.Thread.Address)
            {
                continue;
            }

            if (blocks)
            {
                lost = false;
                return candidate;
            }

            if (candidate.Owner is not null)
            {
                ambiguous |= fromCaller is { } other && other.Key != candidate.Key;
                fromCaller ??= candidate;
            }
        }

        lost = unreadable || !rooted;
        return ambiguous ? null : fromCaller;
    }

    /// <summary>
    /// The lock that the stack refers to, from the blocking call to the end of the calling frame, when it refers to
    /// exactly one lock not held by the thread itself, and another thread holds that lock. This stands in for the calling
    /// frame's stack roots, which the runtime cannot report where the dump lacks the GC information of its code, as heap
    /// dumps that .NET 10 writes on Windows do. On x64 Windows the first words of a frame are the method's that it calls,
    /// which may have left there what an earlier call did.
    /// </summary>
    private Candidate? FromStackMemory(ThreadActivity activity) =>
        activity.ReadCallStack(_heap.Runtime.DataTarget.DataReader, (stack, start) =>
        {
            int callerStart = activity.Frames[activity.CallerIndex].StackPointer + (ulong)FrameReferences.HomeOfArguments(_heap.Runtime.DataTarget.DataReader) is var callerSp && callerSp >= start && callerSp - start < (ulong)stack.Length
                ? (int)(callerSp - start)
                : 0;
            int pointerSize = _heap.Runtime.DataTarget.DataReader.PointerSize;
            return OnlyHeldLock(stack, callerStart, pointerSize, value => NotHeldBy(activity, value) is var (c, idle) ? (c.Key, c.Owner is not null, idle) : null) is { } value
                ? NotHeldBy(activity, value)?.Candidate
                : null;
        });

    /// <summary>
    /// The lock <paramref name="value"/> refers to, unless the thread of <paramref name="activity"/> holds it, and
    /// whether it is a <c>Lock</c> that no thread holds or waits for.
    /// </summary>
    private (Candidate Candidate, bool Idle)? NotHeldBy(ThreadActivity activity, ulong value) =>
        _heap.GetSegmentByAddress(value) is not null && _heap.GetObject(value) is { IsValid: true } obj &&
        Probe(obj) is { } candidate && candidate.Owner?.Address != activity.Thread.Address
            ? (candidate, ThreadingLockState.IsLock(obj.Type) && obj.TryReadField("_state", out uint state) && state == 0)
            : null;

    /// <summary>
    /// The first of the pointer-sized little-endian values of <paramref name="stack"/> that refers to a lock, when the
    /// values refer to exactly one lock and another thread holds it. The values from <paramref name="callerStart"/> on
    /// belong to the calling frame and decide when any of them refers to a lock; there a second lock, held or not,
    /// leaves the answer open. The values before it belong to the blocking frames, which reuse the stack of the calls
    /// the calling frame made earlier, so they hold stale references to locks the thread used and released, such as
    /// the lock inside a <c>ManualResetEventSlim</c> it waited on. There an idle lock, one that no thread holds or
    /// waits for, is skipped, and any second lock leaves the answer open. <paramref name="lockOf"/> gives the identity
    /// of the lock a value refers to, whether another thread holds it, and whether it is idle; or null.
    /// </summary>
    internal static ulong? OnlyHeldLock(
        ReadOnlySpan<byte> stack, int callerStart, int pointerSize, Func<ulong, (ulong Lock, bool Held, bool Idle)?> lockOf)
    {
        if (pointerSize is not (sizeof(uint) or sizeof(ulong)))
        {
            throw new ArgumentOutOfRangeException(nameof(pointerSize), pointerSize, "A pointer has 4 or 8 bytes.");
        }

        callerStart = Math.Clamp(callerStart, 0, stack.Length);
        if (!RefersToLock(stack[callerStart..], pointerSize, lockOf, skipIdle: false, out ulong? onlyHeld))
        {
            RefersToLock(stack[..callerStart], pointerSize, lockOf, skipIdle: true, out onlyHeld);
        }

        return onlyHeld;
    }

    /// <summary>
    /// Whether any pointer-sized value of <paramref name="stack"/> refers to a lock, idle locks left out when
    /// <paramref name="skipIdle"/> is set; <paramref name="onlyHeld"/> is the first value that does, when they all refer
    /// to the same lock and another thread holds it.
    /// </summary>
    private static bool RefersToLock(
        ReadOnlySpan<byte> stack, int pointerSize, Func<ulong, (ulong Lock, bool Held, bool Idle)?> lockOf, bool skipIdle, out ulong? onlyHeld)
    {
        onlyHeld = null;
        ulong? first = null;
        (ulong Lock, bool Held, bool Idle) firstLock = default;
        for (; stack.Length >= pointerSize; stack = stack[pointerSize..])
        {
            ulong value = ThreadActivity.Word(stack, pointerSize);
            if (lockOf(value) is not { } found || (skipIdle && found.Idle))
            {
                continue;
            }

            if (first is null)
            {
                (first, firstLock) = (value, found);
            }
            else if (found.Lock != firstLock.Lock)
            {
                return true;
            }
        }

        onlyHeld = firstLock.Held ? first : null;
        return first is not null;
    }

    /// <summary>The lock <paramref name="obj"/> is or guards, when it is one.</summary>
    private Candidate? Probe(ClrObject obj)
    {
        if (_monitorOwners.TryGetValue(obj.Address, out ClrThread? monitorOwner))
        {
            return new Candidate(obj.Address, obj, _monitorsWithLock.Contains(obj.Address) ? LockKind.ThreadingLock : LockKind.SyncBlock, monitorOwner);
        }

        if (!ThreadingLockState.IsLock(obj.Type))
        {
            return null;
        }

        ClrThread? owner = LockOwner(obj, out bool changesHands);
        return _monitorOfLock.TryGetValue(obj.Address, out ulong monitor)
            ? new Candidate(monitor, _heap.GetObject(monitor), LockKind.ThreadingLock, owner, changesHands)
            : new Candidate(obj.Address, obj, LockKind.ThreadingLock, owner, changesHands);
    }

    private ContendedLock Register(Candidate candidate)
    {
        if (!_locks.TryGetValue(candidate.Key, out ContendedLock? entry))
        {
            entry = new ContendedLock(candidate.Key, candidate.Object.Type?.DisplayName, candidate.Kind, candidate.Owner, candidate.ChangesHands);
            _locks.Add(candidate.Key, entry);
        }

        return entry;
    }

    /// <summary>The thread in a <c>System.Threading.Lock</c>'s <c>_owningThreadId</c>, by managed or OS thread ID as the field's type says.</summary>
    private ClrThread? LockOwner(ClrObject lockObject, out bool changesHands)
    {
        ThreadingLockState? state = ThreadingLockState.Read(_heap, lockObject.Address);
        changesHands = state is { OwnerId: 0, Waiters: > 0 };
        return state switch
        {
            { OwnerId: var id and not 0, OwnerIsManagedId: true } => _byManagedId.GetValueOrDefault((int)id),
            { OwnerId: var id and not 0 } => _byOSId.GetValueOrDefault(unchecked((uint)id)),
            _ => null,
        };
    }

    private List<Deadlock> FindDeadlocks()
    {
        Dictionary<ulong, ulong> waitsFor = [];
        foreach (var (waiter, waited) in _waitedBy)
        {
            if (waited.Owner is { } owner)
            {
                waitsFor.Add(waiter, owner.Address);
            }
        }

        var byManagedId = Comparer<ulong>.Create((x, y) => _byAddress[x].ManagedThreadId.CompareTo(_byAddress[y].ManagedThreadId));
        return [.. FindCycles(waitsFor, byManagedId).Select(cycle => new Deadlock(
            [.. cycle.Select(address => _byAddress[address])],
            [.. cycle.Select(address => _waitedBy[address])]))];
    }

    /// <summary>
    /// The cycles of a graph in which each node points to at most one other: each starts at its lowest node, and they
    /// are ordered by it.
    /// </summary>
    internal static List<T[]> FindCycles<T>(IReadOnlyDictionary<T, T> next, IComparer<T> order)
        where T : notnull
    {
        List<T[]> cycles = [];
        HashSet<T> visited = [];
        List<T> path = [];
        foreach (T start in next.Keys.Order(order))
        {
            path.Clear();
            T node = start;
            bool ended = false;
            while (visited.Add(node))
            {
                path.Add(node);
                if (!next.TryGetValue(node, out node!))
                {
                    ended = true;
                    break;
                }
            }

            // A node revisited on this walk closes a cycle; one visited on an earlier walk does not.
            if (!ended && path.IndexOf(node) is var first and >= 0)
            {
                T[] cycle = [.. path[first..]];
                int lowest = Array.IndexOf(cycle, cycle.Min(order));
                cycles.Add([.. cycle[lowest..], .. cycle[..lowest]]);
            }
        }

        cycles.Sort((x, y) => order.Compare(x[0], y[0]));
        return cycles;
    }

    /// <summary>A lock found on a stack: its identity (the guarded object, or the lock itself), and who holds it.</summary>
    private readonly record struct Candidate(ulong Key, ClrObject Object, LockKind Kind, ClrThread? Owner, bool ChangesHands = false);
}
