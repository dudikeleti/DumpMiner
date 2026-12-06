// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Buffers.Binary;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>A lock that at least one thread waits for.</summary>
internal sealed class ContendedLock(ObjectRef lockObject, LockKind kind, ClrThread? owner)
{
    private readonly List<ClrThread> _waiters = [];

    /// <summary>The locked object: the object a monitor belongs to, or the <c>System.Threading.Lock</c> used directly.</summary>
    public ObjectRef LockObject { get; } = lockObject;

    public LockKind Kind { get; } = kind;

    /// <summary>The thread that holds the lock; null when it is free or its owner is not a live thread.</summary>
    public ClrThread? Owner { get; } = owner;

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
    private const string LockTypeName = "System.Threading.Lock";

    // A blocking call and its caller take a few kilobytes of stack; more than this is not a stack worth scanning.
    private const ulong MaxScannedStackBytes = 64 << 10;

    private readonly ClrHeap _heap;
    private readonly Func<ClrThread, IEnumerable<ClrStackRoot>> _stackRoots;
    private readonly Dictionary<ulong, ClrThread> _byAddress = [];
    private readonly Dictionary<int, ClrThread> _byManagedId = [];
    private readonly Dictionary<uint, ClrThread> _byOSId = [];
    private readonly Dictionary<ulong, ClrThread> _monitorOwners = [];
    private readonly Dictionary<ulong, ulong> _monitorOfLock = [];
    private readonly HashSet<ulong> _monitorsWithLock = [];
    private readonly Dictionary<ulong, ContendedLock> _locks = [];
    private readonly Dictionary<ulong, ContendedLock> _waitedBy = [];

    internal LockTable(ClrRuntime runtime, IEnumerable<ThreadActivity> activities, CancellationToken cancellationToken)
        : this(runtime, activities, static thread => thread.EnumerateStackRoots(), cancellationToken)
    {
    }

    /// <summary>Reads a thread's stack roots with <paramref name="stackRoots"/>, so that tests can leave them out as ClrMD can.</summary>
    internal LockTable(ClrRuntime runtime, IEnumerable<ThreadActivity> activities, Func<ClrThread, IEnumerable<ClrStackRoot>> stackRoots, CancellationToken cancellationToken)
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

        foreach (SyncBlock syncBlock in _heap.EnumerateSyncBlocks())
        {
            if (syncBlock.IsMonitorHeld && _byAddress.TryGetValue(syncBlock.HoldingThreadAddress, out ClrThread? owner))
            {
                _monitorOwners.TryAdd(syncBlock.Object, owner);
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

            if (FindWaitedLock(activity) is not { } candidate)
            {
                unknown.Add(activity.Thread);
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

    /// <summary>The lock a thread waits for; null when it waits for none or the lock could not be identified.</summary>
    public ContendedLock? WaitedBy(ClrThread thread) => _waitedBy.GetValueOrDefault(thread.Address);

    /// <summary>
    /// The lock a thread waits for, from its stack roots or, when ClrMD reports no root in the calling frame, from its
    /// stack memory.
    /// </summary>
    private Candidate? FindWaitedLock(ThreadActivity activity) =>
        FromStackRoots(activity, out bool callerRooted) ?? (callerRooted ? null : FromStackMemory(activity));

    /// <summary>The lock the stack roots name for a blocked thread, for tests that check the stack memory against them.</summary>
    internal string? LockInStackRoots(ThreadActivity activity) => FromStackRoots(activity, out _) is { } candidate ? Hex.Address(candidate.Key) : null;

    /// <summary>
    /// The first lock among the stack roots of the blocking call's frames, or, when those hold none, the only lock held
    /// by another thread among the roots of the calling frame. <paramref name="callerRooted"/> tells whether ClrMD
    /// reported any root in the calling frame.
    /// </summary>
    private Candidate? FromStackRoots(ThreadActivity activity, out bool callerRooted)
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
        foreach (ClrStackRoot root in _stackRoots(activity.Thread))
        {
            if (root.StackFrame is not { } frame || !frameIndex.TryGetValue(frame.StackPointer, out int index) || (callerIndex >= 0 && index > callerIndex))
            {
                continue;
            }

            callerRooted |= index == callerIndex;
            if (root.Object is not { IsValid: true } obj || !seen.Add(obj.Address) || Probe(obj) is not { } candidate ||
                candidate.Owner?.Address == activity.Thread.Address)
            {
                continue;
            }

            if (callerIndex < 0 || index < callerIndex)
            {
                return candidate;
            }

            if (candidate.Owner is not null)
            {
                ambiguous |= fromCaller is { } other && other.Key != candidate.Key;
                fromCaller ??= candidate;
            }
        }

        return ambiguous ? null : fromCaller;
    }

    /// <summary>
    /// The lock that the stack refers to, from the blocking call to the end of the calling frame, when it refers to
    /// exactly one lock not held by the thread itself, and another thread holds that lock. This stands in for the calling
    /// frame's stack roots, which ClrMD 4.2 can leave out on Windows with .NET 10; remove it once ClrMD reports them.
    /// </summary>
    internal string DescribeStackMemory(ThreadActivity activity)
    {
        var text = new System.Text.StringBuilder();
        int caller = activity.CallerIndex;
        text.Append($"caller={caller} frames={activity.Frames.Count}\n");
        for (int i = 0; i < activity.Frames.Count && i <= caller + 1; i++)
        {
            text.Append($"  frame {i} sp={activity.Frames[i].StackPointer:x} {activity.Frames[i].Kind} {activity.Frames[i].Method?.Signature}\n");
        }

        if (caller < 0 || caller + 1 >= activity.Frames.Count) return text.ToString();
        ulong start = ulong.MaxValue;
        for (int i = 0; i <= caller; i++)
        {
            if (activity.Frames[i].StackPointer is var sp and not 0) start = Math.Min(start, sp);
        }

        ulong end = activity.Frames[caller + 1].StackPointer;
        text.Append($"  range {start:x}..{end:x} ({(long)(end - start)} bytes)\n");
        if (end <= start || end - start > MaxScannedStackBytes) return text.ToString();
        IDataReader memory = _heap.Runtime.DataTarget.DataReader;
        byte[] stack = new byte[(int)(end - start)];
        int read = memory.Read(start, stack);
        text.Append($"  read {read}\n");
        for (int offset = 0; offset + memory.PointerSize <= read; offset += memory.PointerSize)
        {
            ulong value = BinaryPrimitives.ReadUInt64LittleEndian(stack.AsSpan(offset));
            if (_heap.GetSegmentByAddress(value) is null || _heap.GetObject(value) is not { IsValid: true } obj) continue;
            string lockText = Probe(obj) is { } c ? $" LOCK key={c.Key:x} kind={c.Kind} owner={c.Owner?.ManagedThreadId.ToString() ?? "none"}{(c.Owner?.Address == activity.Thread.Address ? " (self)" : "")}" : "";
            text.Append($"  +{offset:x} {value:x} {obj.Type?.Name}{lockText}\n");
        }

        return text.ToString();
    }

    private Candidate? FromStackMemory(ThreadActivity activity)
    {
        int caller = activity.CallerIndex;
        if (caller < 0 || caller + 1 >= activity.Frames.Count)
        {
            return null;
        }

        // The stack grows down: the calling frame ends where the frame that called it starts.
        ulong start = ulong.MaxValue;
        for (int i = 0; i <= caller; i++)
        {
            if (activity.Frames[i].StackPointer is var sp and not 0)
            {
                start = Math.Min(start, sp);
            }
        }

        ulong end = activity.Frames[caller + 1].StackPointer;
        if (end <= start || end - start > MaxScannedStackBytes)
        {
            return null;
        }

        IDataReader memory = _heap.Runtime.DataTarget.DataReader;
        int length = (int)(end - start);
        byte[] stack = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            int read = memory.Read(start, stack.AsSpan(0, length));
            return OnlyHeldLock(stack.AsSpan(0, read), memory.PointerSize, value => At(value) is { } c ? (c.Key, c.Owner is not null) : null) is { } value
                ? At(value)
                : null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(stack);
        }

        Candidate? At(ulong value) =>
            _heap.GetSegmentByAddress(value) is not null && _heap.GetObject(value) is { IsValid: true } obj &&
            Probe(obj) is { } candidate && candidate.Owner?.Address != activity.Thread.Address
                ? candidate
                : null;
    }

    /// <summary>
    /// The first of the pointer-sized little-endian values of <paramref name="stack"/> that refers to a lock, when every
    /// value that refers to a lock refers to the same one and another thread holds it. A slot can hold a stale
    /// reference, so a second lock, held or not, leaves the answer open. <paramref name="lockOf"/> gives the identity of
    /// the lock a value refers to and whether another thread holds it, or null.
    /// </summary>
    internal static ulong? OnlyHeldLock(ReadOnlySpan<byte> stack, int pointerSize, Func<ulong, (ulong Lock, bool Held)?> lockOf)
    {
        if (pointerSize is not (sizeof(uint) or sizeof(ulong)))
        {
            throw new ArgumentOutOfRangeException(nameof(pointerSize), pointerSize, "A pointer has 4 or 8 bytes.");
        }

        ulong? first = null;
        (ulong Lock, bool Held) firstLock = default;
        for (; stack.Length >= pointerSize; stack = stack[pointerSize..])
        {
            ulong value = pointerSize == sizeof(ulong) ? BinaryPrimitives.ReadUInt64LittleEndian(stack) : BinaryPrimitives.ReadUInt32LittleEndian(stack);
            if (lockOf(value) is not { } found)
            {
                continue;
            }

            if (first is null)
            {
                (first, firstLock) = (value, found);
            }
            else if (found.Lock != firstLock.Lock)
            {
                return null;
            }
        }

        return firstLock.Held ? first : null;
    }

    /// <summary>The lock <paramref name="obj"/> is or guards, when it is one.</summary>
    private Candidate? Probe(ClrObject obj)
    {
        if (_monitorOwners.TryGetValue(obj.Address, out ClrThread? monitorOwner))
        {
            return new Candidate(obj.Address, obj, _monitorsWithLock.Contains(obj.Address) ? LockKind.ThreadingLock : LockKind.SyncBlock, monitorOwner);
        }

        if (obj.Type?.Name != LockTypeName)
        {
            return null;
        }

        ClrThread? owner = LockOwner(obj);
        return _monitorOfLock.TryGetValue(obj.Address, out ulong monitor)
            ? new Candidate(monitor, _heap.GetObject(monitor), LockKind.ThreadingLock, owner)
            : new Candidate(obj.Address, obj, LockKind.ThreadingLock, owner);
    }

    private ContendedLock Register(Candidate candidate)
    {
        if (!_locks.TryGetValue(candidate.Key, out ContendedLock? entry))
        {
            var lockObject = new ObjectRef { Address = Hex.Address(candidate.Key), Type = candidate.Object.Type?.Name ?? "?" };
            entry = new ContendedLock(lockObject, candidate.Kind, candidate.Owner);
            _locks.Add(candidate.Key, entry);
        }

        return entry;
    }

    /// <summary>
    /// The owner of a <c>System.Threading.Lock</c>. Its <c>_owningThreadId</c> holds the owner's OS thread ID up to
    /// .NET 10 (a <c>uint</c>, or a <c>ulong</c> on macOS) and its managed thread ID from .NET 11 (an <c>int</c>), so the
    /// field type tells them apart. ClrMD reports OS thread IDs as 32-bit values, so a <c>ulong</c> is compared by its low 32 bits.
    /// </summary>
    private ClrThread? LockOwner(ClrObject lockObject) => lockObject.Type?.GetFieldByName("_owningThreadId") switch
    {
        { ElementType: ClrElementType.Int32 } field when field.Read<int>(lockObject.Address, interior: false) is var id and not 0 =>
            _byManagedId.GetValueOrDefault(id),
        { ElementType: ClrElementType.UInt32 } field when field.Read<uint>(lockObject.Address, interior: false) is var osId and not 0 =>
            _byOSId.GetValueOrDefault(osId),
        { ElementType: ClrElementType.UInt64 } field when field.Read<ulong>(lockObject.Address, interior: false) is var osId and not 0 =>
            _byOSId.GetValueOrDefault(unchecked((uint)osId)),
        _ => null,
    };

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
    private readonly record struct Candidate(ulong Key, ClrObject Object, LockKind Kind, ClrThread? Owner);
}
