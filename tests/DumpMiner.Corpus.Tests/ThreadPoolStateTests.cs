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
        Func<ClrType, IEnumerable<ClrMethod>> methods = WorkItemCallback.AllMethods(session);
        Assert.All(queues.Items, item =>
        {
            Assert.True(item.Item.IsValid, $"The slot of an item in the {item.Queue.Kind} queue holds no object.");
            WorkItemCallback callback = WorkItemCallback.Of(item.Item, methods);
            Assert.NotNull(callback.Method);
            Assert.Equal(callback.Kind is WorkItemKind.Callback or WorkItemKind.Task or WorkItemKind.Continuation, callback.Delegate.IsValid);
        });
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
        Assert.Equal(".NET TP Gate", Assert.Single(state.Threads, t => t.Role == ThreadPoolThreadRole.Gate).Name);

        // A worker makes its local queue the first time it runs a work item.
        WorkQueue[] local = [.. state.Queues!.Queues.Where(q => q.Kind == WorkQueueKind.Local)];
        Assert.All(local, q => Assert.Contains(workers, w => w.Thread.Address == q.Owner?.Address));
        Assert.Equal(local.Length, local.Select(q => q.Owner!.Address).Distinct().Count());
        Assert.Equal(local.Select((_, i) => i), local.Select(q => q.Index));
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

        // Each worker took a request and blocks in it, so the requests it did not take still wait.
        int blocked = state.Threads.Count(t => t.Role == ThreadPoolThreadRole.Worker && OpenDump.Frames(t.Thread).Contains(blockingMethod));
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
