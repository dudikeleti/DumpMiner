// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The thread pool of a process: the runtime's counters, its threads, and the work items that wait in its queues.
/// </summary>
/// <param name="Counters">The runtime's counters; null when the pool never started a thread, or the runtime does not show them.</param>
/// <param name="Threads">The pool's threads that are alive, in the order of the runtime's thread list.</param>
/// <param name="Queues">
/// The pool's queues; null when the dump does not show them, as for .NET Framework, or when their fields are not the
/// ones this reader knows.
/// </param>
internal sealed record ThreadPoolState(ThreadPoolCounters? Counters, IReadOnlyList<ThreadPoolThread> Threads, WorkQueues? Queues)
{
    /// <summary>
    /// Reads the pool: the counters from the runtime, the threads from their state flags, names and, for a thread with
    /// no name the runtime gives, the bottom of its stack, and the queues from the core library's statics.
    /// </summary>
    public static ThreadPoolState Read(ClrRuntime runtime, CancellationToken cancellationToken)
    {
        IReadOnlyList<ThreadPoolThread> threads = ThreadPoolThread.Read(runtime, cancellationToken);
        return new ThreadPoolState(ThreadPoolCounters.Read(runtime), threads, WorkQueues.Read(runtime, cancellationToken));
    }
}

/// <summary>The thread pool's own counters, as the runtime keeps them and SOS's <c>threadpool</c> prints them.</summary>
/// <param name="UsingPortableThreadPool">Whether the runtime uses the thread pool written in C# (.NET 6 and later).</param>
/// <param name="UsingWindowsThreadPool">Whether the runtime uses the Windows thread pool (an opt-in on .NET 8 and later).</param>
/// <param name="CpuUtilization">The processor use the pool last measured, from 0 to 100.</param>
/// <param name="MinThreads">The worker threads the pool creates on demand before it starts to throttle.</param>
/// <param name="MaxThreads">The most worker threads the pool can have.</param>
/// <param name="ActiveWorkerThreads">The worker threads running a work item (SOS: Workers Running).</param>
/// <param name="IdleWorkerThreads">The worker threads waiting for work (SOS: Workers Idle).</param>
/// <param name="RetiredWorkerThreads">The worker threads the pool has retired and that have not yet ended.</param>
/// <param name="WindowsThreadPoolThreadCount">The threads of the Windows thread pool; 0 for any other pool.</param>
/// <param name="CompletionPorts">The I/O completion port threads of the pool written in C++ (.NET Framework and .NET Core before 6); null for any other pool.</param>
/// <param name="LegacyWorkRequests">The work requests queued in the pool written in C++; null for any other pool.</param>
internal sealed record ThreadPoolCounters(
    bool UsingPortableThreadPool,
    bool UsingWindowsThreadPool,
    int CpuUtilization,
    int MinThreads,
    int MaxThreads,
    int ActiveWorkerThreads,
    int IdleWorkerThreads,
    int RetiredWorkerThreads,
    int WindowsThreadPoolThreadCount,
    CompletionPortCounters? CompletionPorts,
    IReadOnlyList<LegacyWorkRequest>? LegacyWorkRequests)
{
    // A damaged dump can make the runtime's list of requests endless.
    private const int MaxLegacyWorkRequests = 1 << 16;

    /// <summary>The worker threads that exist: running, idle, or retired but not yet ended (SOS: Workers Total).</summary>
    public int TotalWorkerThreads => ActiveWorkerThreads + IdleWorkerThreads + RetiredWorkerThreads;

    /// <summary>The counters; null when the runtime has no thread pool yet, or the dump does not show it.</summary>
    public static ThreadPoolCounters? Read(ClrRuntime runtime)
    {
        if (runtime.KnownThreadPool is not { } pool)
        {
            return null;
        }

        bool legacy = !pool.UsingPortableThreadPool && !pool.UsingWindowsThreadPool;
        return new ThreadPoolCounters(
            pool.UsingPortableThreadPool,
            pool.UsingWindowsThreadPool,
            pool.CpuUtilization,
            pool.MinThreads,
            pool.MaxThreads,
            pool.ActiveWorkerThreads,
            pool.IdleWorkerThreads,
            pool.RetiredWorkerThreads,
            pool.WindowsThreadPoolThreadCount,
            legacy
                ? new CompletionPortCounters(
                    pool.TotalCompletionPorts, pool.FreeCompletionPorts, pool.MaxFreeCompletionPorts, pool.CompletionPortCurrentLimit,
                    pool.MinCompletionPorts, pool.MaxCompletionPorts)
                : null,
            legacy && pool.HasLegacyData
                ? [.. pool.EnumerateLegacyWorkRequests().Take(MaxLegacyWorkRequests).Select(static r => new LegacyWorkRequest(r.Function, r.Context, r.IsAsyncTimerCallback))]
                : null);
    }
}

/// <summary>The I/O completion port threads of the thread pool written in C++, as SOS's <c>threadpool</c> prints them.</summary>
/// <param name="Total">The completion port threads.</param>
/// <param name="Free">Those waiting for a completion.</param>
/// <param name="MaxFree">The most that may wait before the pool retires some.</param>
/// <param name="CurrentLimit">The number the pool aims for now.</param>
/// <param name="MinLimit">The least the pool keeps.</param>
/// <param name="MaxLimit">The most the pool can have.</param>
internal sealed record CompletionPortCounters(int Total, int Free, int MaxFree, int CurrentLimit, int MinLimit, int MaxLimit);

/// <summary>A work request queued in the thread pool written in C++.</summary>
/// <param name="Function">The native function it calls.</param>
/// <param name="Context">The value it passes to the function.</param>
/// <param name="IsAsyncTimerCallback">Whether it is a timer's callback.</param>
internal sealed record LegacyWorkRequest(ulong Function, ulong Context, bool IsAsyncTimerCallback);

/// <summary>What a thread does for the thread pool.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ThreadPoolThreadRole>))]
public enum ThreadPoolThreadRole
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Runs the work items of the pool's queues.</summary>
    Worker,

    /// <summary>Runs the callbacks of completed I/O, in the pool written in C++.</summary>
    IOCompletion,

    /// <summary>The gate thread, which watches for starvation and adds workers.</summary>
    Gate,

    /// <summary>Waits for the handles that <c>ThreadPool.RegisterWaitForSingleObject</c> registered.</summary>
    Wait,

    /// <summary>Polls an I/O completion port on Windows and queues the callbacks of completed I/O.</summary>
    IOPoller,
}

/// <summary>A thread of the thread pool.</summary>
/// <param name="Thread">The thread.</param>
/// <param name="Role">What it does for the pool.</param>
/// <param name="Name">The name of its <c>Thread</c> object; null when it has none or the object was not found.</param>
internal sealed record ThreadPoolThread(ClrThread Thread, ThreadPoolThreadRole Role, string? Name)
{
    // The names .NET 6 and later give the pool's threads.
    private const string WorkerName = ".NET TP Worker";
    private const string GateName = ".NET TP Gate";
    private const string WaitName = ".NET TP Wait";

    // A helper thread's stack is short; its start is the outermost frame.
    private const int MaxFrames = 64;

    /// <summary>
    /// The alive threads that carry the runtime's thread-pool flags, or the name of a pool thread. The runtime flags its
    /// workers, and also the gate, wait and Windows I/O poller threads, as workers; those are told apart by name, or for a
    /// thread without one, by the method its stack starts in.
    /// </summary>
    public static IReadOnlyList<ThreadPoolThread> Read(ClrRuntime runtime, CancellationToken cancellationToken)
    {
        Dictionary<ulong, ClrObject> objects = ThreadObjects.Read(runtime, runtime.EnumerateHandles(), onlyRunning: true, cancellationToken);
        List<ThreadPoolThread> threads = [];
        foreach (ClrThread thread in runtime.Threads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!thread.IsAlive)
            {
                continue;
            }

            string? name = objects.TryGetValue(thread.Address, out ClrObject managed) ? NameOf(managed) : null;
            ThreadPoolThreadRole? role = name switch
            {
                GateName => ThreadPoolThreadRole.Gate,
                WaitName => ThreadPoolThreadRole.Wait,
                WorkerName => ThreadPoolThreadRole.Worker,
                _ when (thread.State & ClrThreadState.TS_CompletionPortThread) != 0 => ThreadPoolThreadRole.IOCompletion,
                _ when (thread.State & ClrThreadState.TS_TPWorkerThread) != 0 => HelperRole(thread) ?? ThreadPoolThreadRole.Worker,
                _ => null,
            };
            if (role is { } known)
            {
                threads.Add(new ThreadPoolThread(thread, known, name));
            }
        }

        return threads;
    }

    /// <summary>The value of a <c>Thread</c> object's <c>_name</c> field; null when it has none.</summary>
    internal static string? NameOf(ClrObject thread) =>
        (thread.TryReadObjectField("_name", out ClrObject name) || thread.TryReadObjectField("m_Name", out name)) && name is { IsValid: true, Type.IsString: true }
            ? name.AsString()
            : null;

    private static ThreadPoolThreadRole? HelperRole(ClrThread thread)
    {
        foreach (ClrStackFrame frame in ThreadWalk.Frames(thread).Take(MaxFrames))
        {
            switch (frame.Method)
            {
                case { Name: "GateThreadStart", Type.DisplayName: "System.Threading.PortableThreadPool+GateThread" }:
                    return ThreadPoolThreadRole.Gate;
                case { Name: "WaitThreadStart", Type.DisplayName: "System.Threading.PortableThreadPool+WaitThread" }:
                    return ThreadPoolThreadRole.Wait;
                case { Name: "Poll", Type.DisplayName: "System.Threading.PortableThreadPool+IOCompletionPoller" }:
                    return ThreadPoolThreadRole.IOPoller;
            }
        }

        return null;
    }
}

/// <summary>Which of the thread pool's queues a work item waits in.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<WorkQueueKind>))]
public enum WorkQueueKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The global queue the pool takes work from before the normal one (<c>highPriorityWorkItems</c>).</summary>
    HighPriority,

    /// <summary>The global queue (<c>workItems</c>): work queued from outside the pool, or with <c>preferLocal: false</c>.</summary>
    Global,

    /// <summary>The global queue the pool takes work from last (<c>lowPriorityWorkItems</c>), which exists only when a runtime setting turns it on.</summary>
    LowPriority,

    /// <summary>One of the global queues the runtime assigns to groups of workers on machines with many processors (<c>_assignableWorkItemQueues</c>).</summary>
    Assignable,

    /// <summary>The queue of one worker: work it queued itself, which it runs last-in first-out and other workers may steal.</summary>
    Local,
}

/// <summary>The thread pool's queues.</summary>
/// <param name="Queues">Each queue that exists, in the order of <see cref="WorkQueueKind"/>.</param>
/// <param name="Count">The work items in all of them.</param>
/// <param name="LacksItems">Whether a damaged dump lost a part of the queues, so that there can be more of both.</param>
internal sealed record WorkQueues(IReadOnlyList<WorkQueue> Queues, long Count, bool LacksItems = false)
{
    // Bounds for a damaged dump: a segment chain or a queue list longer than this is not a real queue.
    internal const int MaxSegments = 1 << 16;
    internal const int MaxQueues = 1 << 12;

    /// <summary>The work items of every queue, in the order of <see cref="Queues"/>.</summary>
    public IEnumerable<QueuedWorkItem> Items => Queues.SelectMany(static q => q.Items);

    /// <summary>
    /// The queues of .NET 6 and later: the global queues, which <c>ThreadPool.s_workQueue</c> holds, and each worker's
    /// local queue, which <c>ThreadPoolWorkQueue.WorkStealingQueueList</c> lists and the worker's
    /// <c>[ThreadStatic] ThreadPoolWorkQueueThreadLocals.threadLocals</c> names. Empty when the pool never had work;
    /// null when the queues' fields are not the ones this reader knows.
    /// </summary>
    public static WorkQueues? Read(ClrRuntime runtime, CancellationToken cancellationToken)
    {
        if (runtime.CoreLibrary is not { } coreLibrary)
        {
            return null;
        }

        if (coreLibrary.GetTypeByName("System.Threading.ThreadPool") is not { } threadPool)
        {
            return new WorkQueues([], 0, FieldRecords.LacksTypes(coreLibrary));
        }

        if (runtime.AppDomains.FirstOrDefault() is not { } domain || threadPool.GetStaticFieldByName("s_workQueue") is not { } field)
        {
            return null;
        }

        // The queue is created with the pool's first work item.
        ClrObject workQueue = field.ReadObject(domain);
        if (!workQueue.IsValid)
        {
            return new WorkQueues([], 0, LacksItems: !workQueue.IsNull);
        }

        List<WorkQueue> queues = [];
        if (!Add(WorkQueueKind.HighPriority, "highPriorityWorkItems") ||
            !Add(WorkQueueKind.Global, "workItems") ||
            !Add(WorkQueueKind.LowPriority, "lowPriorityWorkItems"))
        {
            return null;
        }

        if (workQueue.TryReadObjectField("_assignableWorkItemQueues", out ClrObject assignable) && assignable is { IsValid: true, IsArray: true })
        {
            ClrArray array = assignable.AsArray();
            for (int i = 0; i < Math.Min(array.Length, MaxQueues); i++)
            {
                if (array.GetObjectValue(i) is { IsNull: false } queue)
                {
                    if (WorkQueue.Segmented(WorkQueueKind.Assignable, i, queue) is not { } read)
                    {
                        return null;
                    }

                    queues.Add(read);
                }
            }
        }

        if (AddLocalQueues(runtime, coreLibrary, domain, queues, cancellationToken) is not { } all)
        {
            return null;
        }

        return new WorkQueues(queues, queues.Sum(static q => q.Count), !all || queues.Any(static q => q.LacksItems));

        bool Add(WorkQueueKind kind, string name)
        {
            // Only the global queue is always there; the low-priority one exists only when the runtime enables it.
            if (!workQueue.TryReadObjectField(name, out ClrObject queue) || queue.IsNull)
            {
                return kind != WorkQueueKind.Global;
            }

            if (WorkQueue.Segmented(kind, -1, queue) is not { } read)
            {
                return false;
            }

            queues.Add(read);
            return true;
        }
    }

    /// <summary>
    /// The workers' local queues, where work a worker queues goes first, each with the worker that owns it. False when a
    /// damaged dump lost the list of them, and null when its fields are not the ones this reader knows.
    /// </summary>
    private static bool? AddLocalQueues(ClrRuntime runtime, ClrModule coreLibrary, ClrAppDomain domain, List<WorkQueue> queues, CancellationToken cancellationToken)
    {
        // The list is created with the first worker that queues locally; before that there are no local items.
        if (coreLibrary.GetTypeByName("System.Threading.ThreadPoolWorkQueue+WorkStealingQueueList") is not { } lists)
        {
            return !FieldRecords.LacksTypes(coreLibrary);
        }

        // The second name is the one before .NET 9.
        if ((lists.GetStaticFieldByName("s_queues") ?? lists.GetStaticFieldByName("_queues")) is not { } field)
        {
            return null;
        }

        ClrObject list = field.ReadObject(domain);
        if (list is not { IsValid: true, IsArray: true })
        {
            return list.IsNull;
        }

        Dictionary<ulong, ClrThread> owners = Owners(runtime, coreLibrary, cancellationToken);
        Dictionary<ulong, int>? makers = null;
        ClrArray array = list.AsArray();
        for (int i = 0; i < Math.Min(array.Length, MaxQueues); i++)
        {
            if (array.GetObjectValue(i) is not { IsNull: false } queue)
            {
                continue;
            }

            // A queue no live thread names belongs to the worker that made it. A worker that exited leaves its queue in
            // the list until the finalizer of its thread-local state runs, which moves the queue's items to the high
            // priority queue and only then takes the queue out of the list.
            ClrThread? owner = owners.GetValueOrDefault(queue.Address);
            int? exited = null;
            if (owner is null && (makers ??= Makers(runtime, coreLibrary, cancellationToken)).TryGetValue(queue.Address, out int maker))
            {
                owner = runtime.Threads.FirstOrDefault(t => t.IsAlive && t.ManagedThreadId == maker);
                exited = owner is null ? maker : null;
            }

            if (WorkQueue.Local(i, queue, owner, exited) is not { } read)
            {
                return null;
            }

            queues.Add(read);
        }

        return true;
    }

    /// <summary>
    /// The managed ID of the thread that made each local queue, by the queue's address, from the thread-local state the
    /// runtime makes for a worker with its queue (<c>ThreadPoolWorkQueueThreadLocals</c>). The state has a finalizer, so
    /// the finalization queue holds every one, also those whose thread exited.
    /// </summary>
    private static Dictionary<ulong, int> Makers(ClrRuntime runtime, ClrModule coreLibrary, CancellationToken cancellationToken)
    {
        Dictionary<ulong, int> makers = [];
        if (coreLibrary.GetTypeByName("System.Threading.ThreadPoolWorkQueueThreadLocals") is not { } locals)
        {
            return makers;
        }

        ClrHeap heap = runtime.Heap;
        foreach (ClrObject state in heap.EnumerateFinalizableObjects().Concat(heap.EnumerateFinalizerRoots().Select(static r => r.Object)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (state.Type?.MethodTable == locals.MethodTable &&
                state.TryReadObjectField("workStealingQueue", out ClrObject queue) && queue is { IsValid: true, IsNull: false } &&
                state.TryReadObjectField("currentThread", out ClrObject thread) && thread is { IsValid: true, IsNull: false } &&
                thread.TryReadField("_managedThreadId", out int id))
            {
                makers.TryAdd(queue.Address, id);
            }
        }

        return makers;
    }

    /// <summary>The worker that owns each local queue, by the queue's address, from each thread's thread-local state.</summary>
    private static Dictionary<ulong, ClrThread> Owners(ClrRuntime runtime, ClrModule coreLibrary, CancellationToken cancellationToken)
    {
        Dictionary<ulong, ClrThread> owners = [];
        if (coreLibrary.GetTypeByName("System.Threading.ThreadPoolWorkQueueThreadLocals") is not { } locals ||
            locals.ThreadStaticFields.FirstOrDefault(static f => f.Name == "threadLocals") is not { IsObjectReference: true } field)
        {
            return owners;
        }

        foreach (ClrThread thread in runtime.Threads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (thread.IsAlive && field.ObjectOn(thread) is { IsValid: true } state &&
                state.TryReadObjectField("workStealingQueue", out ClrObject queue) && queue.IsValid)
            {
                owners.TryAdd(queue.Address, thread);
            }
        }

        return owners;
    }
}

/// <summary>One of the thread pool's queues.</summary>
/// <param name="Kind">Which queue it is.</param>
/// <param name="Index">
/// For an assignable queue, its index in <c>_assignableWorkItemQueues</c>; for a local queue, its index in
/// <c>WorkStealingQueueList.s_queues</c>; -1 for the other queues, of which there is one each.
/// </param>
/// <param name="Queue">The queue object: a <c>ConcurrentQueue&lt;object&gt;</c>, or a worker's <c>WorkStealingQueue</c>.</param>
/// <param name="Owner">For a local queue, the worker that owns it; null for the global queues, and when no live thread owns the queue.</param>
/// <param name="ExitedOwner">For a local queue whose worker has exited, the worker's managed ID; null otherwise.</param>
/// <param name="Count">The work items it holds: the slots from its head to its tail.</param>
/// <param name="LacksItems">Whether a damaged dump lost a part of it, so that it can hold more.</param>
internal sealed record WorkQueue(WorkQueueKind Kind, int Index, ClrObject Queue, ClrThread? Owner, int? ExitedOwner, long Count, bool LacksItems = false)
{
    /// <summary>
    /// The work items it holds, in the order the queue keeps them: oldest first. The global queues run them in that
    /// order; a worker runs its local queue newest first, and other workers steal from it oldest first. A slot that a
    /// thread was still filling when the dump was written reads as an item that is not valid.
    /// </summary>
    public IEnumerable<QueuedWorkItem> Items => Kind == WorkQueueKind.Local ? LocalItems() : SegmentItems();

    /// <summary>A <c>ConcurrentQueue&lt;object&gt;</c>, with the items it holds counted; null when its fields are not the ones this reader knows.</summary>
    internal static WorkQueue? Segmented(WorkQueueKind kind, int index, ClrObject queue)
    {
        if (LacksField(queue, "_head"))
        {
            return null;
        }

        // A queue always has a segment.
        long count = 0;
        bool lost = !queue.TryReadObjectField("_head", out ClrObject segment) || segment.IsNull;
        for (int i = 0; i < WorkQueues.MaxSegments && segment.IsValid; i++)
        {
            if (Segment.Read(segment) is not { } read)
            {
                if (LacksField(segment, "_headAndTail") || LacksField(segment, "_slots"))
                {
                    return null;
                }

                lost = true;
                break;
            }

            count += read.Tail - read.Head;
            segment = read.Next;
        }

        return new WorkQueue(kind, index, queue, Owner: null, ExitedOwner: null, count, lost || (!segment.IsNull && !segment.IsValid));
    }

    /// <summary>A worker's <c>WorkStealingQueue</c>, with the items it holds counted; null when its fields are not the ones this reader knows.</summary>
    internal static WorkQueue? Local(int index, ClrObject queue, ClrThread? owner, int? exitedOwner) =>
        queue.TryReadField("m_headIndex", out int head) && queue.TryReadField("m_tailIndex", out int tail) ? new WorkQueue(WorkQueueKind.Local, index, queue, owner, exitedOwner, Math.Max(0, tail - head))
        : LacksField(queue, "m_headIndex") || LacksField(queue, "m_tailIndex") ? null
        : new WorkQueue(WorkQueueKind.Local, index, queue, owner, exitedOwner, 0, LacksItems: true);

    // Whether the type is known and has no such field, as in a version of .NET that keeps its queues in another way.
    private static bool LacksField(ClrObject of, string field) => of.Type is { } type && type.GetFieldByName(field) is null;

    private IEnumerable<QueuedWorkItem> SegmentItems()
    {
        if (!Queue.TryReadObjectField("_head", out ClrObject segment))
        {
            yield break;
        }

        for (int i = 0; i < WorkQueues.MaxSegments && segment.IsValid; i++)
        {
            if (Segment.Read(segment) is not { } read)
            {
                yield break;
            }

            ClrArray slots = read.Slots.AsArray();
            for (long at = read.Head; at < read.Tail; at++)
            {
                // A slot is a struct of the item and its sequence number; the queue's index wraps with the mask.
                ClrObject item = slots.ObjectIn((int)(at & read.Mask), "Item");
                yield return new QueuedWorkItem(this, item);
            }

            segment = read.Next;
        }
    }

    private IEnumerable<QueuedWorkItem> LocalItems()
    {
        if (!Queue.TryReadField("m_headIndex", out int head) || !Queue.TryReadField("m_tailIndex", out int tail) ||
            !Queue.TryReadField("m_mask", out int mask) || !Queue.TryReadObjectField("m_array", out ClrObject items) || items is not { IsValid: true, IsArray: true })
        {
            yield break;
        }

        ClrArray array = items.AsArray();
        for (long at = head; at < head + Math.Min(Math.Max(0, tail - head), array.Length); at++)
        {
            yield return new QueuedWorkItem(this, array.GetObjectValue((int)(at & mask)));
        }
    }

    /// <summary>
    /// One segment of a <c>ConcurrentQueue&lt;T&gt;</c>: its slots, the head and tail of the items it holds (tail minus
    /// head, at most its length), the mask that maps an index to a slot, and the next segment.
    /// </summary>
    private readonly record struct Segment(ClrObject Slots, long Head, long Tail, long Mask, ClrObject Next)
    {
        public static Segment? Read(ClrObject segment)
        {
            if (!segment.TryReadValueTypeField("_headAndTail", out ClrValueType headAndTail) || headAndTail.Type?.GetFieldByName("Head") is null ||
                !segment.TryReadObjectField("_slots", out ClrObject slots) || slots is not { IsValid: true, IsArray: true } ||
                !segment.TryReadField("_frozenForEnqueues", out bool frozen))
            {
                return null;
            }

            int length = slots.AsArray().Length;
            long head = headAndTail.ReadField<int>("Head");
            long tail = headAndTail.ReadField<int>("Tail");

            // A frozen segment takes no more items, and marks that by adding twice its length to the tail.
            if (frozen)
            {
                tail -= 2L * length;
            }

            long mask = segment.TryReadField("_slotsMask", out int slotsMask) ? slotsMask : length - 1;

            // ClrMD answers false for a null reference as well as for a missing field; null ends the chain.
            ClrObject next = segment.TryReadObjectField("_nextSegment", out ClrObject following) ? following : default;
            return new Segment(slots, head, head + Math.Clamp(tail - head, 0, length), mask, next);
        }
    }
}

/// <summary>A work item that waits in one of the thread pool's queues.</summary>
/// <param name="Queue">The queue that holds it.</param>
/// <param name="Item">The work item; not valid when its slot was still being filled.</param>
internal sealed record QueuedWorkItem(WorkQueue Queue, ClrObject Item)
{
    /// <summary>What the item will run.</summary>
    public WorkItemCallback Callback => WorkItemCallback.Of(Item);
}

/// <summary>How a work item runs its code.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<WorkItemKind>))]
public enum WorkItemKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A delegate queued with <c>ThreadPool.QueueUserWorkItem</c> or <c>UnsafeQueueUserWorkItem</c>, with its state.</summary>
    Callback,

    /// <summary>A task with a delegate to run, from <c>Task.Run</c>, <c>Task.Factory.StartNew</c> or <c>ContinueWith</c>.</summary>
    Task,

    /// <summary>
    /// An async method that resumes after an await: its state machine box, a continuation that runs it, or the task of a
    /// call that runtime async runs.
    /// </summary>
    AsyncMethod,

    /// <summary>A continuation of an await that runs a delegate.</summary>
    Continuation,

    /// <summary>Any other object that implements <c>IThreadPoolWorkItem</c>: the pool calls its <c>Execute</c> method.</summary>
    WorkItem,
}

/// <summary>
/// A method of a type, as ClrMD reads it, or, for one ClrMD cannot read, as the runtime's method table slot and the
/// module's metadata name it: in some heap dumps of Windows ClrMD makes no method of a slot's method descriptor.
/// </summary>
/// <param name="Name">The method's name in its module's metadata.</param>
/// <param name="Method">ClrMD's method; null when ClrMD cannot read it.</param>
/// <param name="Unread">The method as the slot and the metadata name it, when ClrMD cannot read it; null otherwise.</param>
/// <param name="Entry">The address the runtime calls for the method, as its slot keeps it; 0 when not known.</param>
internal readonly record struct TypeMethod(string? Name, ClrMethod? Method, MethodRef? Unread, ulong Entry = 0);

/// <summary>What a work item will run.</summary>
/// <param name="Kind">How the item runs it.</param>
/// <param name="Method">
/// The method: the delegate's method, the <c>MoveNext</c> of an async method's state machine, the method that a
/// runtime-async call resumes first, or the item's <c>Execute</c>; null when the runtime cannot name it, or ClrMD cannot
/// read it (<paramref name="Unread"/>).
/// </param>
/// <param name="Delegate">The delegate the item calls; not valid when the item runs its own code.</param>
/// <param name="Target">
/// The object the method runs on: the delegate's target, the box of an async method's state machine, or the item
/// itself, as for a runtime-async call; not valid for a static method.
/// </param>
/// <param name="State">The state the item passes to its delegate; not valid when it passes none, or null.</param>
/// <param name="Unread">The method, when ClrMD cannot read it, as the runtime's slot and the module's metadata name it.</param>
internal sealed record WorkItemCallback(WorkItemKind Kind, ClrMethod? Method, ClrObject Delegate, ClrObject Target, ClrObject State, MethodRef? Unread = null)
{
    private const string CompletionActionInvoker = "System.Threading.Tasks.CompletionActionInvoker";
    private const string ThreadPoolWorkItem = "System.Threading.IThreadPoolWorkItem";

    /// <summary>The method the item will run, as reports name it; null when it cannot be named.</summary>
    public MethodRef? Called => Method is { } method ? ClrMapping.Method(method) : Unread;

    /// <summary>What <paramref name="item"/> will run when the pool takes it from its queue.</summary>
    /// <param name="item">The work item.</param>
    /// <param name="methods">
    /// Lists the methods of a type. ClrMD lists only those the runtime made an entry point for, which leaves out a method
    /// that never ran, such as the <c>Execute</c> of the first item of its type; the runtime's own list of method table
    /// slots has them all (<see cref="AllMethods"/>). By default, ClrMD's list.
    /// </param>
    /// <param name="runtimeAsync">Names the methods of calls that runtime async runs; without it, such a call runs the runtime's own delegate.</param>
    public static WorkItemCallback Of(ClrObject item, Func<ClrType, IEnumerable<TypeMethod>>? methods = null, RuntimeAsyncCalls? runtimeAsync = null)
    {
        methods ??= ClrMDMethods;
        if (item.Type is not { DisplayName: { } name } type)
        {
            return new WorkItemCallback(WorkItemKind.WorkItem, null, default, default, default);
        }

        if (IsStateMachineBox(name))
        {
            return MoveNext(WorkItemKind.AsyncMethod, item, default, default, methods);
        }

        if (Reference(item, "_callback") is { IsDelegate: true } callback)
        {
            return FromDelegate(WorkItemKind.Callback, callback, Reference(item, "_state"), methods);
        }

        if (runtimeAsync?.Of(item) is { Methods: [{ Method: { } resumed, Continuation: var continuing }, ..] })
        {
            return new WorkItemCallback(WorkItemKind.AsyncMethod, resumed, Reference(item, "m_action"), item, continuing);
        }

        if (ClrTasks.IsTask(type))
        {
            return Reference(item, "m_action") is { IsDelegate: true } action
                ? FromDelegate(WorkItemKind.Task, action, Reference(item, "m_stateObject"), methods)
                : Execute(item, methods);
        }

        if (Reference(item, "m_action") is { IsDelegate: true } continuation)
        {
            return FromDelegate(WorkItemKind.Continuation, continuation, default, methods);
        }

        // Runs a task's completion action, which is the box of an async method that awaits the task, or an object of
        // the task library, such as the promise of Task.WhenAll.
        if (name == CompletionActionInvoker && Reference(item, "_action") is { IsValid: true } completion)
        {
            return completion.Type?.DisplayName is { } actionName && IsStateMachineBox(actionName)
                ? MoveNext(WorkItemKind.AsyncMethod, completion, default, default, methods)
                : Found(WorkItemKind.Continuation, FindMethod(completion.Type, "Invoke", "System.Threading.Tasks.ITaskCompletionAction.Invoke", methods), default, completion, default);
        }

        return Execute(item, methods);
    }

    /// <summary>
    /// Lists every method of a type from the runtime's method table slots, as SOS's <c>dumpmt -md</c> does, those that
    /// never ran included, then from its metadata those it declares that no slot names, as when a heap dump lacks the
    /// slot; ClrMD's list where the data access library cannot list the slots.
    /// </summary>
    public static Func<ClrType, IEnumerable<TypeMethod>> AllMethods(DumpSession session) => type =>
        session.Dac?.SlotsOf(type.MethodTable, type.Methods.Length) is { } slots && session.Runtime is { } runtime
            ? Listed(session, runtime, type, slots)
            : ClrMDMethods(type);

    /// <summary>What a callback delegate that the runtime calls with <paramref name="state"/> will run, as for a timer.</summary>
    public static WorkItemCallback OfDelegate(ClrObject @delegate, ClrObject state, Func<ClrType, IEnumerable<TypeMethod>>? methods = null) =>
        FromDelegate(WorkItemKind.Callback, @delegate, state, methods ?? ClrMDMethods);

    private static IEnumerable<TypeMethod> ClrMDMethods(ClrType type) => type.Methods.Select(static m => new TypeMethod(m.Name, m, null));

    // A slot's method that ClrMD cannot read is named from the type's metadata by the token the runtime gives for it, when
    // the method is of the type's module and the type declares it: the slot of a base type's method holds a token of the
    // base type's module, and the same token names another method in this one. Each slot of a method keeps its address,
    // as both of a value type's: its virtual slot, which holds the unboxing stub, and its own. A method the type declares
    // that no slot names, as when a heap dump lacks the slot, is named from the metadata alone, with the method descriptor
    // its module maps the token to.
    internal static IEnumerable<TypeMethod> Listed(DumpSession session, ClrRuntime runtime, ClrType type, IReadOnlyList<DacSlot> slots)
    {
        Dictionary<uint, string>? declared = null;
        HashSet<uint> named = [];
        foreach (DacSlot slot in slots.Where(static s => s.MethodDesc != 0))
        {
            if (runtime.GetMethodByHandle(slot.MethodDesc) is { } method)
            {
                if (method.Type?.Module?.Address == type.Module.Address)
                {
                    named.Add((uint)method.MetadataToken);
                }

                yield return new TypeMethod(method.Name, method, null, slot.Entry);
                continue;
            }

            declared ??= Declared(session, type);
            if (slot.Token is { } token && declared.TryGetValue(token, out string? name) && OfModule(session, type, slot, token, name))
            {
                named.Add(token);
                yield return new TypeMethod(name, null, UnreadMethod(type, name, slot.Name, token, slot.MethodDesc), slot.Entry);
            }
        }

        declared ??= Declared(session, type);
        foreach ((uint token, string name) in declared)
        {
            if (named.Add(token))
            {
                ulong methodDesc = session.Dac?.MethodDescOf(type.Module.Address, token, type.MethodTable) ?? 0;
                yield return new TypeMethod(name, null, UnreadMethod(type, name, methodDesc != 0 ? session.Dac!.MethodName(methodDesc) : null, token, methodDesc));
            }
        }
    }

    // The runtime gives no module for a method it cannot describe, which is why ClrMD cannot read it, as for one that never
    // ran. The module's map of its definitions then says whether the token names the slot's method there. A method can have
    // more than one descriptor under one token, of which the map gives one: a value type's virtual slot holds the unboxing
    // stub of its method, and .NET 11 makes two of an async method. For another, the runtime's own name of the slot's
    // method says whether the type declares it.
    private static bool OfModule(DumpSession session, ClrType type, DacSlot slot, uint token, string name) =>
        slot.Module == type.Module.Address
        || (slot.Module == 0 && session.Dac is { } dac
            && (dac.MappedMethodDesc(type.Module.Address, token) == slot.MethodDesc
                || (type.DisplayName is { } typeName && slot.Name?.StartsWith($"{typeName}.{name}(", StringComparison.Ordinal) == true)));

    private static MethodRef UnreadMethod(ClrType type, string name, string? signature, uint token, ulong methodDesc) => new()
    {
        Name = $"{type.DisplayName ?? "?"}.{name}",
        Signature = signature,
        Module = ClrMapping.FileName(type.Module.Name),
        MetadataToken = $"0x{token:x8}",
        MethodDesc = methodDesc != 0 ? Hex.Address(methodDesc) : null,
    };

    /// <summary>The methods <paramref name="type"/> declares, by token, as its module's metadata names them; none when it cannot be read.</summary>
    private static Dictionary<uint, string> Declared(DumpSession session, ClrType type)
    {
        Dictionary<uint, string> declared = [];
        if (type.Module.IsDynamic || type.MetadataToken >> 24 != (int)TableIndex.TypeDef)
        {
            return declared;
        }

        using MetadataReaderProvider? metadata = new ModuleSources(session, type.Module).Metadata()?.Provider;
        try
        {
            if (metadata?.GetMetadataReader() is { } reader && (type.MetadataToken & 0xFFFFFF) is var row and >= 1 && row <= reader.GetTableRowCount(TableIndex.TypeDef))
            {
                foreach (MethodDefinitionHandle handle in reader.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(row)).GetMethods())
                {
                    declared[(uint)MetadataTokens.GetToken(handle)] = reader.GetString(reader.GetMethodDefinition(handle).Name);
                }
            }
        }
        catch (BadImageFormatException)
        {
            // A damaged table leaves the methods it holds unnamed.
        }

        return declared;
    }

    /// <summary>
    /// The method a delegate calls and the object it calls it on; when that object is an async method's state machine
    /// box, as for the action that resumes an await, that method's <c>MoveNext</c>. Of a multicast delegate, the first
    /// method it calls.
    /// </summary>
    private static WorkItemCallback FromDelegate(WorkItemKind kind, ClrObject @delegate, ClrObject state, Func<ClrType, IEnumerable<TypeMethod>> methods)
    {
        ClrObject first = @delegate.Type is { } type && ClrDelegates.Layout(type) is { } layout
            ? ClrDelegates.Invocations(@delegate, layout).FirstOrDefault()
            : @delegate;
        ClrObject target = first.IsValid && ClrDelegates.Target(first) is { } held ? held : default;
        if (target.Type?.DisplayName is { } targetName && IsStateMachineBox(targetName))
        {
            return MoveNext(WorkItemKind.AsyncMethod, target, @delegate, state, methods);
        }

        ClrMethod? method = first.IsValid ? ClrDelegates.Method(first) : null;
        return method is null && target.Type is { } targetType && BySlot(first, targetType, methods) is { } slot
            ? Found(kind, slot, @delegate, target, state)
            : new WorkItemCallback(kind, method, @delegate, target, state);
    }

    // ClrMD makes no method of a method desc whose native code it cannot find, as of a method that never ran; the slots
    // of the type the delegate calls a method of keep the address the delegate holds, and name the method.
    private static TypeMethod? BySlot(ClrObject @delegate, ClrType type, Func<ClrType, IEnumerable<TypeMethod>> methods)
    {
        ulong[] called = [.. ClrDelegates.CodeAddresses(@delegate)];
        for (ClrType? current = type; current is not null && called.Length > 0; current = current.BaseType)
        {
            foreach (TypeMethod method in methods(current))
            {
                if (method.Entry != 0 && called.Contains(method.Entry))
                {
                    return method;
                }
            }
        }

        return null;
    }

    private static WorkItemCallback Execute(ClrObject item, Func<ClrType, IEnumerable<TypeMethod>> methods) =>
        Found(WorkItemKind.WorkItem, FindMethod(item.Type, "Execute", $"{ThreadPoolWorkItem}.Execute", methods), default, item, default);

    private static WorkItemCallback Found(WorkItemKind kind, TypeMethod? found, ClrObject @delegate, ClrObject target, ClrObject state) =>
        new(kind, found?.Method, @delegate, target, state, found?.Unread);

    /// <summary>Whether a type is the box that keeps an async method's state machine and runs its <c>MoveNext</c>.</summary>
    internal static bool IsStateMachineBox(string typeName) => ClrTasks.StateMachineType(typeName) is not null;

    /// <summary>
    /// The <c>MoveNext</c> of the state machine in a box: the box's <c>StateMachine</c> field holds it, a struct in a
    /// release build and an object of its own in a debug build or for an async iterator.
    /// </summary>
    private static WorkItemCallback MoveNext(WorkItemKind kind, ClrObject box, ClrObject @delegate, ClrObject state, Func<ClrType, IEnumerable<TypeMethod>> methods)
    {
        if (box.Type?.GetFieldByName("StateMachine") is not { } field)
        {
            return new WorkItemCallback(kind, null, @delegate, box, state);
        }

        ClrType? machine = field.IsObjectReference ? box.ReadObjectField("StateMachine").Type : field.Type;
        return Found(kind, FindMethod(machine, "MoveNext", "System.Runtime.CompilerServices.IAsyncStateMachine.MoveNext", methods), @delegate, box, state);
    }

    /// <summary>The method named <paramref name="name"/>, or implementing an interface's as <paramref name="explicitName"/>, on a type or the nearest base type.</summary>
    private static TypeMethod? FindMethod(ClrType? type, string name, string explicitName, Func<ClrType, IEnumerable<TypeMethod>> methods)
    {
        for (ClrType? current = type; current is not null; current = current.BaseType)
        {
            foreach (TypeMethod method in methods(current))
            {
                if (method.Name == name || method.Name == explicitName)
                {
                    return method;
                }
            }
        }

        return null;
    }

    private static ClrObject Reference(ClrObject obj, string name) => obj.TryReadObjectField(name, out ClrObject value) && value.IsValid ? value : default;
}
