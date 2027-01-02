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
                $"{item.Item.Type?.DisplayName} ({callback.Kind}): no method named. The runtime's slots of the type: {string.Join(", ", session.Dac?.SlotsOf(item.Item.Type!.MethodTable, item.Item.Type.Methods.Length)?.Select(s => $"{s.Name} 0x{s.MethodDesc:x} token {s.Token:x8}") ?? [])}");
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

    /// <summary>
    /// A heap dump can lack the slot of the method an item will run, as it lacked that of the explicit <c>Execute</c> of a
    /// typed work item queue on Windows. The type's list then names the method from the metadata of the type, with the
    /// method descriptor its module maps the token to: without the slot of each method ClrMD reads for an item, the list
    /// still names that method, by its token and method descriptor.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_method_whose_slot_the_dump_lacks_is_named_from_the_metadata_of_its_type(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.IsNetFramework, ".NET Framework keeps its queues in other fields, which the reader does not know.");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        Assert.SkipWhen(session.Dac is null, $"The runtime's library of {id} is not loaded.");
        WorkQueues queues = Assert.IsType<WorkQueues>(WorkQueues.Read(runtime, TestContext.Current.CancellationToken));
        Func<ClrType, IEnumerable<TypeMethod>> methods = WorkItemCallback.AllMethods(session);

        int compared = 0;
        foreach (ClrMethod method in queues.Items.Select(i => WorkItemCallback.Of(i.Item, methods).Method).OfType<ClrMethod>().DistinctBy(m => m.MethodDesc))
        {
            if (method.Type is not { } type || session.Dac.SlotsOf(type.MethodTable, type.Methods.Length) is not { } slots)
            {
                continue;
            }

            // Without every slot of the method: a value type's method has a second, that of its unboxing stub.
            string token = $"0x{method.MetadataToken:x8}";
            DacSlot[] without = [.. slots.Where(s => s.MethodDesc != method.MethodDesc && !(s.Token == (uint)method.MetadataToken && s.Module == type.Module.Address))];
            TypeMethod named = Assert.Single(WorkItemCallback.Listed(session, runtime, type, without), m => m.Unread?.MetadataToken == token);
            // ClrMD names an explicit implementation without the interface; the metadata with it.
            Assert.True(named.Name == method.Name || named.Name!.EndsWith($".{method.Name}", StringComparison.Ordinal), $"{token} of {type.DisplayName}: the metadata names {named.Name}, ClrMD {method.Name}.");
            // The module's map holds the method descriptor of a method the runtime loaded, of the type itself, not of a
            // generic definition. A value type's virtual slot holds the descriptor of its unboxing stub, the map that of
            // the method: two descriptors of the one method.
            Assert.True(
                named.Unread!.MethodDesc is not { } mapped || mapped == Hex.Address(method.MethodDesc)
                    || (type.IsValueType && session.Dac.MethodName(Convert.ToUInt64(mapped, 16)) is { } name && name == session.Dac.MethodName(method.MethodDesc)),
                $"{token} of {type.DisplayName}: the map gives {named.Unread.MethodDesc}, the slot {Hex.Address(method.MethodDesc)}.");
            compared++;
        }

        Assert.SkipWhen(compared == 0, $"No item of {id} runs a method ClrMD reads.");
    }

    /// <summary>
    /// A token names a method in its own module only: a slot ClrMD cannot read takes its name from the type's metadata when
    /// its method is of the type's module, and not when it is of another, as a base type's method from the core library
    /// whose token names another method of the type.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_slot_takes_its_name_from_the_metadata_of_its_own_module_only(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.IsNetFramework, ".NET Framework keeps its queues in other fields, which the reader does not know.");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        Assert.SkipWhen(session.Dac is null, $"The runtime's library of {id} is not loaded.");
        WorkQueues queues = Assert.IsType<WorkQueues>(WorkQueues.Read(runtime, TestContext.Current.CancellationToken));
        ClrType? type = queues.Items.Select(i => i.Item.Type).OfType<ClrType>().FirstOrDefault(t => t.Module.Address != runtime.BaseClassLibrary.Address && WorkItemCallback.Listed(session, runtime, t, []).Any());
        Assert.SkipWhen(type is null, $"No item of {id} is of a type outside the core library that declares a method.");

        // A method descriptor ClrMD cannot read, and a token the type declares.
        TypeMethod declared = WorkItemCallback.Listed(session, runtime, type, []).First();
        uint token = Convert.ToUInt32(declared.Unread!.MetadataToken, 16);
        const ulong entry = 0x1000;
        DacSlot Slot(ulong module) => new(0, entry, 8, DacJitKind.Unknown, 0, null, token, module);

        Assert.Equal(entry, Assert.Single(WorkItemCallback.Listed(session, runtime, type, [Slot(type.Module.Address)]), m => m.Unread?.MetadataToken == declared.Unread.MetadataToken).Entry);
        Assert.Equal(0UL, Assert.Single(WorkItemCallback.Listed(session, runtime, type, [Slot(runtime.BaseClassLibrary.Address)]), m => m.Unread?.MetadataToken == declared.Unread.MetadataToken).Entry);

        // Where the runtime gives no module, as for a method it cannot describe, the module's map of its definitions decides.
        DacSlot Described(ulong methodDesc) => new(0, entry, methodDesc, DacJitKind.Unknown, 0, null, token, 0);
        Assert.Equal(0UL, Assert.Single(WorkItemCallback.Listed(session, runtime, type, [Described(8)]), m => m.Unread?.MetadataToken == declared.Unread.MetadataToken).Entry);
        if (session.Dac.MappedMethodDesc(type.Module.Address, token) is not 0 and var mapped)
        {
            Assert.Single(WorkItemCallback.Listed(session, runtime, type, [Described(mapped)]), m => m.Entry == entry);
        }
    }

    /// <summary>
    /// The runtime describes no method that ClrMD cannot read, as one that never ran, and gives no module for it. Its slot
    /// still names it from the metadata of the type that declares it, with the address the slot keeps: the one a delegate
    /// that calls the method holds. The runtime's own name of the method says which type declares it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_slot_clrmd_cannot_read_keeps_its_address_when_its_type_declares_the_method(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.IsNetFramework, "The library of .NET Framework lists slots by number, without tokens.");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        Assert.SkipWhen(session.Dac is null, $"The runtime's library of {id} is not loaded.");

        int compared = 0;
        foreach (ClrType type in runtime.Heap.EnumerateObjects().Select(o => o.Type).OfType<ClrType>().DistinctBy(t => t.MethodTable))
        {
            if (type.DisplayName is not { } name || session.Dac.SlotsOf(type.MethodTable, type.Methods.Length) is not { } slots)
            {
                continue;
            }

            DacSlot[] unread = [.. slots.Where(s => s.Entry != 0 && s.MethodDesc != 0 && s.Name?.StartsWith($"{name}.", StringComparison.Ordinal) == true && runtime.GetMethodByHandle(s.MethodDesc) is null)];
            if (unread.Length == 0)
            {
                continue;
            }

            TypeMethod[] listed = [.. WorkItemCallback.Listed(session, runtime, type, slots)];
            foreach (DacSlot slot in unread)
            {
                Assert.True(
                    listed.Any(m => m.Entry == slot.Entry && m.Unread?.MethodDesc == Hex.Address(slot.MethodDesc) && slot.Name!.StartsWith($"{name}.{m.Name}(", StringComparison.Ordinal)),
                    $"{slot.Name}: the list of {name} keeps no entry 0x{slot.Entry:x} for its method 0x{slot.MethodDesc:x} (token {slot.Token:x8}, module 0x{slot.Module:x}).");
                compared++;
            }
        }

        Assert.SkipWhen(compared == 0, $"ClrMD reads the method of every slot of the types on the heap of {id}.");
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
        Assert.InRange(workers.Length, counters.TotalWorkerThreads - WorkersBeingStarted(dump), counters.TotalWorkerThreads);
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
        Dictionary<ulong, (int Id, ulong Native)> makers = QueueMakers(dump.Runtime);
        HashSet<ulong> alive = [.. dump.Runtime.Threads.Where(static t => t.IsAlive).Select(static t => t.Address)];
        Assert.Empty(makers.Where(m => alive.Contains(m.Value.Native)).Select(static m => m.Key).Except(local.Select(static q => q.Queue.Address)));
        Assert.All(local, q =>
        {
            if (q.Owner is { } owner)
            {
                Assert.Contains(workers, w => w.Thread.Address == owner.Address);
                Assert.Null(q.ExitedOwner);
                return;
            }

            Assert.True(makers.TryGetValue(q.Queue.Address, out var maker), $"No thread-local state of the pool holds the queue at {q.Queue.Address:x}.");
            Assert.Equal(maker.Id, q.ExitedOwner);
            Assert.DoesNotContain(dump.Runtime.Threads, t => t.IsAlive && t.ManagedThreadId == maker.Id);
        });
        Assert.Equal(local.Length, local.Select(q => (q.Owner?.Address, q.ExitedOwner)).Distinct().Count());
        Assert.Equal(local.Select((_, i) => i), local.Select(q => q.Index));
    }

    // The managed ID and the runtime's thread of the one that made each local queue, by the queue's address, from every
    // object of the pool's thread-local state on the heap.
    private static Dictionary<ulong, (int Id, ulong Native)> QueueMakers(ClrRuntime runtime)
    {
        Dictionary<ulong, (int, ulong)> makers = [];
        foreach (ClrObject state in runtime.Heap.EnumerateObjects().Where(o => o.Type?.DisplayName == "System.Threading.ThreadPoolWorkQueueThreadLocals"))
        {
            ClrObject queue = state.ReadObjectField("workStealingQueue");
            ClrObject thread = state.ReadObjectField("currentThread");
            if (!queue.IsNull && !thread.IsNull)
            {
                makers.Add(queue.Address, (thread.ReadField<int>("_managedThreadId"), thread.ReadField<nuint>("_DONT_USE_InternalThread")));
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
        // the registers of the worker the starved pool started last, while the dump was written, and the runtime's library
        // then walks none of its frames. Its stack still holds the address the blocking method goes on from, which is the
        // same in every worker. The references the runtime reports for that stack cannot show the method: it reports none
        // of a frame whose code has no GC information in the dump, as a .NET 10 heap dump on Windows lacks it.
        ThreadPoolThread[] workers = [.. state.Threads.Where(t => t.Role == ThreadPoolThreadRole.Worker)];
        ThreadPoolThread[] unwalked = [.. workers.Where(w => ThreadRegisters.Read(dump.Runtime.DataTarget.DataReader, w.Thread.OSThreadId, new byte[ThreadRegisters.ContextSize]) is null)];
        Assert.InRange(unwalked.Length, 0, 1);
        ulong[] returns =
        [
            .. workers.Except(unwalked).SelectMany(w => ThreadWalk.Frames(w.Thread))
                .Where(f => f.Method is { } method && OpenDump.SourceName(method) == blockingMethod)
                .Select(f => f.InstructionPointer).Distinct(),
        ];
        Assert.All(unwalked, w => Assert.True(
            StackWords(w.Thread).Any(returns.Contains),
            $"The stack of worker {w.Thread.ManagedThreadId}, which has no registers in the dump, holds no address {blockingMethod} goes on from."));
        int blocked = unwalked.Length + workers.Except(unwalked).Count(w => OpenDump.Frames(w.Thread).Contains(blockingMethod));
        Assert.InRange(blocked, state.Counters!.ActiveWorkerThreads - WorkersBeingStarted(dump), state.Counters.ActiveWorkerThreads);
        Assert.Equal(corpusCase.Facts["queuedWorkItems"]!.GetValue<int>(), state.Queues!.Count + blocked);
        QueuedWorkItem[] items = [.. state.Queues.Items];
        if (items.Length == 0)
        {
            // On a machine with many processors the pool can have a worker for each request by then.
            return;
        }

        Assert.All(items, item => Assert.Equal(WorkQueueKind.Global, item.Queue.Kind));
        WorkItemCallback[] callbacks = [.. items.Select(i => i.Callback)];
        Assert.All(callbacks, c => Assert.Equal(WorkItemKind.Callback, c.Kind));
        Assert.All(items, i => Assert.Equal("System.Threading.QueueUserWorkItemCallbackDefaultContext", i.Item.Type?.DisplayName));

        // One lambda, queued in a loop over one closure.
        ClrMethod method = Assert.Single(callbacks.Select(c => c.Method!).DistinctBy(m => m.MethodDesc));
        Assert.StartsWith("DumpMiner.Corpus.Scenarios.SyncOverAsyncScenario+", method.Type.DisplayName, StringComparison.Ordinal);
        ClrObject target = Assert.Single(callbacks.Select(c => c.Target).DistinctBy(t => t.Address));
        Assert.Equal(method.Type.DisplayName, target.Type?.DisplayName);
        Assert.All(callbacks, c => Assert.False(c.State.IsValid));
    }

    /// <summary>
    /// The workers whose threads do not run yet: the pool counts a worker before it starts its thread, and a dump can be
    /// taken in between. The thread that starts one is in <c>MaybeAddWorkingWorker</c> until the new one runs.
    /// </summary>
    private static int WorkersBeingStarted(OpenDump dump) =>
        dump.Runtime.Threads.Count(static t => OpenDump.Frames(t).Contains("System.Threading.PortableThreadPool+WorkerThread.MaybeAddWorkingWorker"));

    // The words of a thread's stack from the innermost frame the runtime reports references of, which it finds without the
    // thread's registers, to the end of the memory the dump holds there.
    private static IEnumerable<ulong> StackWords(ClrThread thread)
    {
        IDataReader memory = thread.Runtime.DataTarget.DataReader;
        ulong at = thread.EnumerateStackRoots().Select(r => r.StackFrame?.StackPointer ?? 0).Where(sp => sp != 0).Min();
        while (memory.ReadPointer(at, out ulong word))
        {
            yield return word;
            at += (ulong)memory.PointerSize;
        }
    }
}
