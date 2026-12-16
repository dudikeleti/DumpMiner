// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The thread pool of every corpus dump: its counters, its threads and the work items in its queues, checked against
/// the runtime's thread flags and against the work the scenarios queued.
/// </summary>
public sealed class ThreadPoolStateTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_queue_lists_as_many_items_as_it_counts_and_names_what_each_will_run(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.IsNetFramework, ".NET Framework keeps its queues in other fields, which the reader does not know.");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;

        WorkQueues queues = Assert.IsType<WorkQueues>(WorkQueues.Read(runtime, TestContext.Current.CancellationToken));

        Assert.Equal(queues.Count, ThreadPoolQueue.CountQueuedWorkItems(runtime));
        Assert.Equal(queues.Queues.Sum(q => q.Count), queues.Count);
        Assert.Equal(queues.Queues.Select(q => q.Kind).Order(), queues.Queues.Select(q => q.Kind));
        Assert.All(queues.Queues, q => Assert.Equal(q.Count, q.Items.Count()));
        Func<ClrType, IEnumerable<TypeMethod>> methods = WorkItemCallback.AllMethods(session);
        Assert.All(queues.Items, item =>
        {
            Assert.True(item.Item.IsValid, $"The slot of an item in the {item.Queue.Kind} queue holds no object.");
            WorkItemCallback callback = WorkItemCallback.Of(item.Item, methods);
            // In some heap dumps of Windows ClrMD makes no method of a slot's descriptor; the runtime's slot and the
            // module's metadata name it then.
            Assert.True(
                callback.Called is not null,
                $"{item.Item.Type?.Name} ({callback.Kind}): no method named. The runtime's slots of the type: {string.Join(", ", session.Dac?.SlotsOf(item.Item.Type!.MethodTable, item.Item.Type.Methods.Length)?.Select(s => $"{s.Name} 0x{s.MethodDesc:x} token {s.Token:x8}") ?? [])}");
            Assert.Equal(callback.Method is null, callback.Unread is not null);
            Assert.Equal(callback.Kind is WorkItemKind.Callback or WorkItemKind.Task or WorkItemKind.Continuation, callback.Delegate.IsValid);
        });
    }

    /// <summary>
    /// ClrMD makes no method of a method desc whose native code it cannot find, as of a method that never ran, so it
    /// names no method for a delegate that calls one through its fixup precode. Such an item is named by the slot of its
    /// target's type that holds the address the delegate calls: the method desc the precode keeps.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void An_item_whose_method_clrmd_cannot_read_is_named_by_the_slot_its_delegate_calls(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.IsNetFramework, ".NET Framework keeps its queues in other fields, which the reader does not know.");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        Assert.SkipWhen(session.Dac is null, $"The runtime's library of {id} is not loaded.");
        MemoryRange[] fixups = [.. runtime.EnumerateClrNativeHeaps().Where(h => h.Kind == NativeHeapKind.FixupPrecodeHeap).Select(h => h.MemoryRange)];
        WorkQueues queues = Assert.IsType<WorkQueues>(WorkQueues.Read(runtime, TestContext.Current.CancellationToken));
        Func<ClrType, IEnumerable<TypeMethod>> methods = WorkItemCallback.AllMethods(session);

        int compared = 0;
        foreach (QueuedWorkItem item in queues.Items)
        {
            WorkItemCallback callback = WorkItemCallback.Of(item.Item, methods);
            if (callback.Kind is not (WorkItemKind.Callback or WorkItemKind.Task or WorkItemKind.Continuation)
                || callback.Delegate.Type is not { } type || ClrDelegates.Layout(type) is not { } layout
                || ClrDelegates.Invocations(callback.Delegate, layout).FirstOrDefault() is not { IsValid: true } first
                || ClrDelegates.Method(first) is not null
                || ClrDelegates.CodeAddresses(first).FirstOrDefault(a => fixups.Any(h => h.Contains(a))) is not (not 0 and var precode))
            {
                continue;
            }

            // Only a fixup precode: the library crashes on a return buffer stub.
            ulong methodDesc = session.Dac.MethodDescAt(precode, out _);
            Assert.True(methodDesc != 0, $"The precode at {precode:x} of the item at {item.Item.Address:x} keeps no method desc.");
            Assert.Equal(Hex.Address(methodDesc), callback.Called?.MethodDesc);
            compared++;
        }

        Assert.SkipWhen(compared == 0, $"No item of {id} calls a method ClrMD cannot read through a fixup precode.");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_pool_threads_are_the_workers_the_runtime_counts_and_each_local_queue_has_its_worker(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();

        ThreadPoolState state = ThreadPoolState.Read(dump.Runtime, TestContext.Current.CancellationToken);

        ThreadPoolThread[] workers = [.. state.Threads.Where(t => t.Role == ThreadPoolThreadRole.Worker)];
        int flagged = dump.Runtime.Threads.Count(t => t.IsAlive && (t.State & (ClrThreadState.TS_TPWorkerThread | ClrThreadState.TS_CompletionPortThread)) != 0);
        Assert.Equal(flagged, state.Threads.Count);
        if (state.Counters is not { } counters)
        {
            Assert.Empty(state.Threads);
            return;
        }

        if (corpusCase.IsNetFramework)
        {
            // The pool written in C++ counts its I/O completion threads apart, and its threads have no names.
            Assert.False(counters.UsingPortableThreadPool);
            Assert.NotNull(counters.CompletionPorts);
            return;
        }

        Assert.True(counters.UsingPortableThreadPool);
        Assert.Null(counters.CompletionPorts);
        Assert.Null(counters.LegacyWorkRequests);
        Assert.Equal(counters.TotalWorkerThreads, workers.Length);
        Assert.InRange(counters.MinThreads, 1, counters.MaxThreads);
        Assert.InRange(counters.CpuUtilization, 0, 100);
        Assert.All(workers, w => Assert.Equal(".NET TP Worker", w.Name));

        // The pool starts its gate thread the first time it asks for a worker (PortableThreadPool.RequestWorker), and the
        // thread then waits for the next time it is needed instead of exiting. So a pool with a worker has one, and a pool
        // that was never asked for one, as in a program that does all its work on its own threads, has none.
        ThreadPoolThread[] gates = [.. state.Threads.Where(t => t.Role == ThreadPoolThreadRole.Gate)];
        Assert.InRange(gates.Length, workers.Length > 0 ? 1 : 0, 1);
        Assert.All(gates, g => Assert.Equal(".NET TP Gate", g.Name));

        // A worker makes its local queue the first time it runs a work item. A worker that exits leaves its queue listed
        // until the finalizer of its thread-local state runs; that state, found here by a walk of the whole heap, names the
        // thread that made the queue.
        WorkQueue[] local = [.. state.Queues!.Queues.Where(q => q.Kind == WorkQueueKind.Local)];
        Dictionary<ulong, int>? makers = local.Any(q => q.Owner is null) ? QueueMakers(dump.Runtime) : null;
        Assert.All(local, q =>
        {
            if (q.Owner is { } owner)
            {
                Assert.Contains(workers, w => w.Thread.Address == owner.Address);
                Assert.Null(q.ExitedOwner);
                return;
            }

            Assert.True(makers!.TryGetValue(q.Queue.Address, out int maker), $"No thread-local state of the pool holds the queue at {q.Queue.Address:x}.");
            Assert.Equal(maker, q.ExitedOwner);
            Assert.DoesNotContain(dump.Runtime.Threads, t => t.IsAlive && t.ManagedThreadId == maker);
        });
        Assert.Equal(local.Length, local.Select(q => (q.Owner?.Address, q.ExitedOwner)).Distinct().Count());
        Assert.Equal(local.Select((_, i) => i), local.Select(q => q.Index));
    }

    // The managed ID of the thread that made each local queue, by the queue's address, from every object of the pool's
    // thread-local state on the heap.
    private static Dictionary<ulong, int> QueueMakers(ClrRuntime runtime)
    {
        Dictionary<ulong, int> makers = [];
        foreach (ClrObject state in runtime.Heap.EnumerateObjects().Where(o => o.Type?.Name == "System.Threading.ThreadPoolWorkQueueThreadLocals"))
        {
            ClrObject queue = state.ReadObjectField("workStealingQueue");
            ClrObject thread = state.ReadObjectField("currentThread");
            if (!queue.IsNull && !thread.IsNull)
            {
                makers.Add(queue.Address, thread.ReadField<int>("_managedThreadId"));
            }
        }

        return makers;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Requests_wait_in_the_global_queue_while_the_workers_that_took_the_others_block(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario is "sync-over-async" or "sync-over-async-result", $"{id} queues no requests to a starved pool.");
        using OpenDump dump = corpusCase.Open();
        string blockingMethod = corpusCase.Facts["blockingMethod"]!.GetValue<string>();

        ThreadPoolState state = ThreadPoolState.Read(dump.Runtime, TestContext.Current.CancellationToken);

        // Each worker took a request and blocks in it, so the requests it did not take still wait. A Windows dump can lack
        // the registers of the worker the starved pool started last, while the dump was written: the runtime's library
        // then walks none of its frames, yet the references the runtime reports for its stack still come from frames of
        // the blocking method.
        ThreadPoolThread[] workers = [.. state.Threads.Where(t => t.Role == ThreadPoolThreadRole.Worker)];
        ThreadPoolThread[] unwalked = [.. workers.Where(w => ThreadRegisters.Read(dump.Runtime.DataTarget.DataReader, w.Thread.OSThreadId, new byte[ThreadRegisters.ContextSize]) is null)];
        Assert.InRange(unwalked.Length, 0, 1);
        Assert.All(unwalked, w => Assert.Contains(
            blockingMethod,
            w.Thread.EnumerateStackRoots().Select(r => dump.Runtime.GetMethodByInstructionPointer(r.StackFrame?.InstructionPointer ?? 0)).OfType<ClrMethod>().Select(OpenDump.SourceName)));
        int blocked = unwalked.Length + workers.Except(unwalked).Count(w => OpenDump.Frames(w.Thread).Contains(blockingMethod));
        Assert.Equal(state.Counters!.ActiveWorkerThreads, blocked);
        Assert.Equal(corpusCase.Facts["queuedWorkItems"]!.GetValue<int>(), state.Queues!.Count + blocked);
        QueuedWorkItem[] items = [.. state.Queues.Items];
        Assert.All(items, item => Assert.Equal(WorkQueueKind.Global, item.Queue.Kind));
        WorkItemCallback[] callbacks = [.. items.Select(i => i.Callback)];
        Assert.All(callbacks, c => Assert.Equal(WorkItemKind.Callback, c.Kind));
        Assert.All(items, i => Assert.Equal("System.Threading.QueueUserWorkItemCallbackDefaultContext", i.Item.Type?.Name));

        // One lambda, queued in a loop over one closure.
        ClrMethod method = Assert.Single(callbacks.Select(c => c.Method!).DistinctBy(m => m.MethodDesc));
        Assert.StartsWith("DumpMiner.Corpus.Scenarios.SyncOverAsyncScenario+", method.Type.Name, StringComparison.Ordinal);
        ClrObject target = Assert.Single(callbacks.Select(c => c.Target).DistinctBy(t => t.Address));
        Assert.Equal(method.Type.Name, target.Type?.Name);
        Assert.All(callbacks, c => Assert.False(c.State.IsValid));
    }
}
