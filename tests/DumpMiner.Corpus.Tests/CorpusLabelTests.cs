// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Proves that every generated dump really shows what its labels claim, by checking the facts directly
/// with ClrMD. Rules are later measured against these labels, so a wrong label would make a wrong rule
/// look right.
/// </summary>
public sealed class CorpusLabelTests
{
    /// <summary>Problem categories the corpus uses (corpus/README.md). Anything else in a label is a typo.</summary>
    private static readonly HashSet<string> KnownProblems =
    [
        "unhandled-exception", "exception-in-flight", "deadlock", "lock-contention", "sync-over-async", "thread-pool-starvation",
        "memory-leak", "memory-growth", "large-retention", "blocked-finalizer", "finalizer-backlog", "loh-fragmentation",
        "native-memory", "unobserved-task-exception", "timer-leak",
    ];

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public static TheoryData<string> Variants => CorpusCase.VariantIds();

    [Theory]
    [MemberData(nameof(Cases))]
    public void DumpInspector_opens_the_runtime_with_a_verified_dac(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        var summary = DumpInspector.Summarize(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

        var runtime = Assert.Single(summary.Runtimes);
        Assert.Null(runtime.Error);
        Assert.Equal(corpusCase.IsNetFramework ? RuntimeKind.Framework : RuntimeKind.Core, runtime.Kind);
        Assert.True(runtime.Dac is { Verification: DacVerification.BuildIdentity }, $"DAC not verified: {string.Join(" ", runtime.DacNotes)}");
        Assert.True(runtime.Threads > 0);
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void Dump_variants_show_the_same_process_and_threads(string id)
    {
        var (corpusCase, variant) = CorpusCase.LoadVariant(id);
        using var dump = corpusCase.Open();
        using var other = DataTarget.LoadDump(variant.Path);

        Assert.Equal(dump.ProcessId, other.DataReader.ProcessId);
        var threads = Assert.IsAssignableFrom<IThreadReader>(other.DataReader).EnumerateOSThreadIds().ToHashSet();
        Assert.All(dump.Runtime.Threads.Where(t => t.IsAlive && t.OSThreadId != 0), t => Assert.Contains(t.OSThreadId, threads));
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void Minidump_variant_has_the_threads_but_not_the_heap(string id)
    {
        var (corpusCase, variant) = CorpusCase.LoadVariant(id);
        Assert.Equal("mini", variant.Type);

        var summary = DumpInspector.Summarize(variant.Path, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

        var runtime = Assert.Single(summary.Runtimes);
        Assert.Null(runtime.Error);
        Assert.True(runtime.Threads > 0);

        // .NET still lists the heap's segments in a minidump; what is missing is the objects in them. A few heap
        // pages can still be there, so a heap walk may find a handful of objects (one of 5,025 in slow-finalizer).
        using var full = corpusCase.Open();
        using var mini = corpusCase.Open(variant.Path);
        int inFull = ScenarioObjects(full);
        int inMini = ScenarioObjects(mini);
        Assert.True(inFull > 0 && inMini * 10 <= inFull, $"Scenario objects: {inMini} in the minidump, {inFull} in the full dump.");
    }

    private static int ScenarioObjects(OpenDump dump) =>
        dump.Heap.EnumerateObjects().Count(o => o.Type?.Name?.StartsWith("DumpMiner.Corpus.", StringComparison.Ordinal) == true);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Labels_use_known_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        var expected = corpusCase.Expected;
        var tolerated = corpusCase.Tolerated;
        var all = expected.Concat(tolerated).ToList();

        if (corpusCase.Problem == "none")
        {
            Assert.Empty(expected);
        }
        else
        {
            Assert.Contains(expected, f => f.Problem == corpusCase.Problem);
        }

        Assert.All(all, f => Assert.Contains(f.Problem, KnownProblems));

        // A dump records no owner of native memory, so its labels name none.
        Assert.All(expected.Where(static f => f.Problem != "native-memory"), f => Assert.NotEmpty(f.Subjects));
        Assert.Empty(expected.Select(f => f.Problem).Intersect(tolerated.Select(f => f.Problem)));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Labelled_subjects_exist_in_the_dump(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var dump = corpusCase.Open();

        var subjects = corpusCase.Expected.Concat(corpusCase.Tolerated).SelectMany(f => f.Subjects).Distinct();

        Assert.All(subjects, s => Assert.True(dump.Contains(s), $"{s.Kind} {s.Id} is not in the dump"));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Dump_shows_the_labelled_facts(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var dump = corpusCase.Open();
        var facts = corpusCase.Facts;

        switch (corpusCase.Scenario)
        {
            case "idle":
                Assert.Empty(facts);
                Assert.Null(dump.Runtime.Threads.Select(t => t.CurrentException).FirstOrDefault(e => e is not null));
                break;

            case "unhandled-exception":
                {
                    var thread = dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>());
                    AssertException(thread.CurrentException, facts);
                    break;
                }

            case "async-void-crash":
                {
                    ClrThread thread = Assert.Single(dump.Runtime.Threads, t => t.CurrentException is not null);
                    AssertException(thread.CurrentException, facts);

                    // The crashing thread only runs the thread pool's rethrow; the thrower is in the exception's stack trace alone.
                    Assert.DoesNotContain(facts["throwingMethod"]!.GetValue<string>(), OpenDump.Frames(thread));
                    break;
                }

            case "handled-exception":
                {
                    // Caught and done: the exception is only in the job's log, and nothing is in flight on the thread.
                    var importer = facts["importer"]!;
                    var importerThread = dump.Thread(importer["managedThreadId"]!.GetValue<int>());
                    Assert.Null(importerThread.CurrentException);
                    Assert.Contains(importer["waitingMethod"]!.GetValue<string>(), OpenDump.Frames(importerThread));
                    ClrObject rejected = dump.StaticObject(importer["rejectedBy"]!.GetValue<string>());
                    Assert.Equal(importer["rejected"]!.GetValue<int>(), rejected.ReadField<int>("_size"));
                    ClrException logged = AssertException(rejected.ReadObjectField("_items").AsArray().GetObjectValue(0).AsException(), facts);
                    Assert.Contains(importer["catchingMethod"]!.GetValue<string>(), OpenDump.Frames(logged.StackTrace));

                    // Caught and still in the handler: in flight, but handled.
                    var retrier = facts["retrier"]!;
                    var retrierThread = dump.Thread(retrier["managedThreadId"]!.GetValue<int>());
                    AssertException(retrierThread.CurrentException, facts);
                    Assert.Contains(retrier["catchingMethod"]!.GetValue<string>(), OpenDump.Frames(retrierThread));

                    Assert.Single(dump.Runtime.Threads, t => t.CurrentException is not null);
                    break;
                }

            case "deadlock" or "deadlock-three-way" or "threading-lock-deadlock":
                AssertDeadlock(dump, facts);
                break;

            case "large-heap":
                {
                    AssertDeadlock(dump, facts["deadlock"]!.AsObject());

                    // Checked without walking the heap, which takes minutes at this size.
                    ClrObject entries = dump.StaticObject(facts["retainedBy"]!.GetValue<string>());
                    Assert.Equal(facts["entryCount"]!.GetValue<int>(), entries.ReadField<int>("_size"));
                    Assert.Equal(
                        facts["entryType"]!.GetValue<string>(),
                        entries.ReadObjectField("_items").AsArray().GetObjectValue(0).Type?.Name);
                    long heapBytes = dump.Heap.Segments.Sum(s => (long)s.ObjectRange.Length);
                    long requested = facts["heapBytesRequested"]!.GetValue<long>();
                    Assert.True(heapBytes >= requested, $"the heap holds {heapBytes:N0} bytes, less than the {requested:N0} requested");
                    break;
                }

            case "busy-lock":
                {
                    var owner = facts["owner"]!;
                    var ownerThread = dump.Thread(owner["managedThreadId"]!.GetValue<int>());
                    Assert.Contains(owner["method"]!.GetValue<string>(), OpenDump.Frames(ownerThread));

                    // The owner waits for no lock, so no thread can be part of a cycle.
                    Assert.Empty(dump.LockWaits(ownerThread));

                    string waitingMethod = facts["waitingMethod"]!.GetValue<string>();
                    string lockType = facts["lockType"]!.GetValue<string>();
                    foreach (var waiter in facts["waiters"]!.AsArray())
                    {
                        var thread = dump.Thread(waiter!["managedThreadId"]!.GetValue<int>());
                        Assert.Contains(waitingMethod, OpenDump.Frames(thread));
                        AssertWaitsFor(dump, thread, ownerThread.ManagedThreadId, lockType);
                    }

                    break;
                }

            case "sync-over-async" or "sync-over-async-result":
                {
                    string blockingMethod = facts["blockingMethod"]!.GetValue<string>();
                    int blocked = dump.Runtime.Threads.Count(t => OpenDump.Frames(t).Contains(blockingMethod));
                    Assert.True(blocked >= facts["minimumBlockedThreads"]!.GetValue<int>(), $"only {blocked} threads are blocked in {blockingMethod}");
                    break;
                }

            case "winforms-sync-over-async" or "wpf-sync-over-async" or "winforms-blocked-on-task" or "winforms-application-context"
                or "winforms-flooded-queue" or "winforms-wait-all" or "wpf-wait-with-timeout" or "winforms-no-context":
                {
                    int threadId = facts["uiThread"]!["managedThreadId"]!.GetValue<int>();
                    Assert.Contains(facts["blockingMethod"]!.GetValue<string>(), OpenDump.Frames(dump.Thread(threadId)));
                    ClrObject? context = SynchronizationContextOf(dump, threadId);
                    Assert.Equal(facts["synchronizationContext"]?.GetValue<string>(), context?.Type?.Name);
                    Assert.NotEmpty(dump.Objects(facts["waiterType"]!.GetValue<string>()));

                    // One call of the awaiting method, still suspended: when its continuation is queued, it waits in
                    // the UI thread's queue, otherwise for data that never arrives.
                    Assert.Single(dump.AsyncStateMachines(facts["awaitingMethod"]!.GetValue<string>()));

                    // The callbacks the thread queued to itself before it blocked are still queued.
                    int queuedAhead = facts["queuedAhead"]!.GetValue<int>();
                    if (queuedAhead > 0)
                    {
                        int queued = QueuedToWindowsForms(context!.Value);
                        Assert.True(queued > queuedAhead, $"{queued} callbacks are queued");
                    }

                    if (facts["deadlockCheck"]!.GetValue<string>() == "can-end-otherwise")
                    {
                        Assert.Contains(dump.Heap.EnumerateObjects(), o => o.Type?.Name?.StartsWith("System.Threading.Tasks.Task+DelayPromise", StringComparison.Ordinal) == true);
                    }

                    break;
                }

            case "awaiting-requests":
                {
                    string awaitingMethod = facts["awaitingMethod"]!.GetValue<string>();
                    var (client, _) = OpenDump.SplitMember(awaitingMethod);
                    Assert.DoesNotContain(dump.Runtime.Threads, t => OpenDump.Frames(t).Any(f => f.StartsWith(client, StringComparison.Ordinal)));
                    Assert.Equal(facts["pendingRequests"]!.GetValue<int>(), dump.AsyncStateMachines(awaitingMethod).Count());
                    break;
                }

            case "event-handler-leak":
                {
                    string leakedType = facts["leakedType"]!.GetValue<string>();
                    int leaked = facts["leakedCount"]!.GetValue<int>();
                    Assert.Equal(leaked, dump.Objects(leakedType).Count());
                    Assert.Equal(leaked, OpenDump.InvocationCount(dump.StaticObject(facts["retainedBy"]!.GetValue<string>())));
                    AssertOnlyDelegatesReference(dump, leakedType);
                    break;
                }

            case "singleton-event-leak":
                {
                    string leakedType = facts["leakedType"]!.GetValue<string>();
                    int leaked = facts["leakedCount"]!.GetValue<int>();
                    Assert.Equal(leaked, dump.Objects(leakedType).Count());
                    ClrObject singleton = dump.StaticObject(facts["root"]!.GetValue<string>());
                    var (_, eventField) = OpenDump.SplitMember(facts["retainedBy"]!.GetValue<string>());
                    Assert.Equal(leaked, OpenDump.InvocationCount(singleton.ReadObjectField(eventField)));
                    AssertOnlyDelegatesReference(dump, leakedType);
                    break;
                }

            case "subscribed-widgets":
                {
                    string widgetType = facts["widgetType"]!.GetValue<string>();
                    int widgets = facts["widgetCount"]!.GetValue<int>();
                    Assert.Equal(widgets, dump.Objects(widgetType).Count());
                    Assert.Equal(widgets, OpenDump.InvocationCount(dump.StaticObject(facts["subscribedTo"]!.GetValue<string>())));

                    // Every widget is also on the dashboard, so the event is not the only thing that keeps it alive.
                    Assert.Equal(widgets, dump.StaticObject(facts["heldBy"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Contains(dump.ReferrerTypes(widgetType), t => !OpenDump.IsDelegate(t));
                    break;
                }

            case "batch-in-progress":
                {
                    var run = facts["thread"]!;
                    var thread = dump.Thread(run["managedThreadId"]!.GetValue<int>());
                    Assert.Contains(run["method"]!.GetValue<string>(), OpenDump.Frames(thread));

                    // The statements: a list that only grew and keeps most of the heap alive, held only by the stack.
                    string statementType = facts["statementType"]!.GetValue<string>();
                    int statements = facts["statementCount"]!.GetValue<int>();
                    ClrObject done = AssertOnlyStackHolds(dump, $"System.Collections.Generic.List<{statementType}>");
                    Assert.Equal(statements, done.ReadField<int>("_size"));
                    Assert.Equal(statements, done.ReadField<int>("_version"));
                    var statementObjects = dump.Objects(statementType).ToList();
                    Assert.Equal(statements, statementObjects.Count);
                    Assert.All(dump.ReferrerTypes(statementType), t => Assert.Equal($"{statementType}[]", t.Name));
                    long statementBytes = statementObjects.Sum(s => (long)(s.Size + s.ReadObjectField("_page").Size));
                    long heapBytes = dump.Heap.EnumerateObjects().Where(o => o.IsValid && !o.IsFree).Sum(o => (long)o.Size);
                    Assert.True(statementBytes * 2 > heapBytes, $"the statements take {statementBytes:N0} of {heapBytes:N0} heap bytes");

                    // The run's progress: held only by the stack, and its event is all that references the page counters.
                    string counterType = facts["counterType"]!.GetValue<string>();
                    int counters = facts["counterCount"]!.GetValue<int>();
                    ClrObject progress = AssertOnlyStackHolds(dump, facts["progressType"]!.GetValue<string>());
                    Assert.Equal(counters, OpenDump.InvocationCount(progress.ReadObjectField("Advanced")));
                    Assert.Equal(counters, dump.Objects(counterType).Count());
                    AssertOnlyDelegatesReference(dump, counterType);

                    // The previews: subscribed to a static event, and also in a list that only the stack holds.
                    string previewType = facts["previewType"]!.GetValue<string>();
                    int previews = facts["previewCount"]!.GetValue<int>();
                    Assert.Equal(previews, dump.Objects(previewType).Count());
                    Assert.Equal(previews, OpenDump.InvocationCount(dump.StaticObject(facts["subscribedTo"]!.GetValue<string>())));
                    ClrObject open = AssertOnlyStackHolds(dump, $"System.Collections.Generic.List<{previewType}>");
                    Assert.Equal(previews, open.ReadField<int>("_size"));
                    Assert.Contains(dump.ReferrerTypes(previewType), t => !OpenDump.IsDelegate(t));
                    break;
                }

            case "blocked-finalizer":
                {
                    ClrThread finalizer = Assert.Single(dump.Runtime.Threads, t => t.IsFinalizer);
                    Assert.Contains(facts["blockingMethod"]!.GetValue<string>(), OpenDump.Frames(finalizer));
                    AssertQueuedForFinalization(dump, facts["blockedType"]!.GetValue<string>(), facts["minimumQueued"]!.GetValue<int>());
                    break;
                }

            case "slow-finalizer":
                {
                    ClrThread finalizer = Assert.Single(dump.Runtime.Threads, t => t.IsFinalizer);
                    Assert.Contains(facts["finalizerMethod"]!.GetValue<string>(), OpenDump.Frames(finalizer));
                    int queued = AssertQueuedForFinalization(dump, facts["wrapperType"]!.GetValue<string>(), facts["minimumQueued"]!.GetValue<int>());

                    // Every wrapper entered the queue at once, so a shorter queue proves the finalizer finished some.
                    int finishedAtLeast = facts["finalizedBeforeDump"]!.GetValue<int>();
                    Assert.True(
                        queued <= facts["created"]!.GetValue<int>() - finishedAtLeast,
                        $"{queued} wrappers are still queued, so fewer than {finishedAtLeast} were finalized");
                    break;
                }

            case "finalizer-lock-wait":
                {
                    ClrThread finalizer = Assert.Single(dump.Runtime.Threads, t => t.IsFinalizer);
                    Assert.Contains(facts["finalizerMethod"]!.GetValue<string>(), OpenDump.Frames(finalizer));

                    var owner = facts["owner"]!;
                    var ownerThread = dump.Thread(owner["managedThreadId"]!.GetValue<int>());
                    Assert.Contains(owner["method"]!.GetValue<string>(), OpenDump.Frames(ownerThread));
                    Assert.Empty(dump.LockWaits(ownerThread));
                    AssertWaitsFor(dump, finalizer, ownerThread.ManagedThreadId, facts["lockType"]!.GetValue<string>());

                    AssertQueuedForFinalization(dump, facts["queuedType"]!.GetValue<string>(), facts["minimumQueued"]!.GetValue<int>());
                    break;
                }

            case "dictionary-cache":
                {
                    int entries = facts["entryCount"]!.GetValue<int>();
                    ClrObject sessions = dump.StaticObject(facts["retainedBy"]!.GetValue<string>());
                    Assert.Equal(entries, sessions.ReadField<int>("_count") - sessions.ReadField<int>("_freeCount"));
                    Assert.Equal(entries, dump.Objects(facts["entryType"]!.GetValue<string>()).Count());
                    break;
                }

            case "large-object-cache":
                {
                    var arrays = LargeArrays(dump, facts);
                    Assert.True(arrays.Count >= facts["minimumCount"]!.GetValue<int>(), $"only {arrays.Count} large arrays");
                    break;
                }

            case "thread-static-cache":
                {
                    // A full garbage collection ran before the dump. The exited thread's buffers would have survived
                    // it only if the runtime still reported that thread's value of the field.
                    var pages = LargeArrays(dump, facts);
                    Assert.Equal(facts["arrayCount"]!.GetValue<int>(), pages.Count);
                    ClrThreadStaticField field = dump.ThreadStaticField(facts["retainedBy"]!.GetValue<string>());
                    var spoolers = dump.Runtime.Threads.Where(t => field.IsInitialized(t) && field.ReadObject(t).IsValid).ToList();
                    Assert.Equal(facts["threadIds"]!.AsArray().Select(static id => id!.GetValue<int>()).Order(), spoolers.Select(static t => t.ManagedThreadId).Order());
                    Assert.Equal(
                        pages.Select(static p => p.Address).Order(),
                        spoolers.Select(t => field.ReadObject(t).AsArray())
                            .SelectMany(kept => Enumerable.Range(0, kept.Length).Select(i => kept.GetObjectValue(i).Address))
                            .Order());
                    Assert.False(dump.Thread(facts["exitedThreadId"]!.GetValue<int>()).IsAlive);
                    break;
                }

            case "bounded-cache":
                {
                    int capacity = facts["capacity"]!.GetValue<int>();
                    ClrObject cache = dump.StaticObject(facts["retainedBy"]!.GetValue<string>());
                    Assert.Equal(capacity, cache.ReadField<int>("_capacity"));
                    Assert.Equal(capacity, cache.ReadObjectField("_entries").ReadField<int>("_size"));
                    Assert.Equal(facts["evicted"]!.GetValue<int>(), cache.ReadField<int>("_evicted"));
                    Assert.Equal(capacity, LargeArrays(dump, facts).Count);
                    break;
                }

            case "loh-fragmentation" or "loh-fragmentation-oom" or "loh-compacted" or "loh-few-holes" or "loh-mostly-live":
                {
                    int documents = facts["documents"]!.GetValue<int>();
                    ClrObject thumbnailList = dump.StaticObject(facts["thumbnailsHeldBy"]!.GetValue<string>());
                    Assert.Equal(documents, thumbnailList.ReadField<int>("_size"));
                    ClrArray items = thumbnailList.ReadObjectField("_items").AsArray();
                    var thumbnails = Enumerable.Range(0, documents).Select(i => items.GetObjectValue(i)).ToList();
                    Assert.All(thumbnails, t => Assert.Equal(facts["thumbnailBytes"]!.GetValue<int>(), t.AsArray().Length));

                    // Free blocks of the large object heap that a large object fits in: one per freed upload buffer, unless
                    // the heap was compacted.
                    var lohObjects = dump.Heap.Segments.Where(s => s.Kind == GCSegmentKind.Large).SelectMany(s => s.EnumerateObjects()).ToList();
                    var holes = lohObjects.Where(o => o.IsFree && o.Size >= 85_000).ToList();
                    if (corpusCase.Scenario == "loh-compacted")
                    {
                        Assert.Empty(holes);
                    }
                    else
                    {
                        Assert.Equal(documents, holes.Count);
                        long freed = holes.Sum(h => (long)h.Size);
                        Assert.True(freed >= facts["uploadBytes"]!.GetValue<long>(), $"only {freed:N0} bytes of holes");
                    }

                    if (corpusCase.Scenario == "loh-fragmentation-oom")
                    {
                        AssertException(dump.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()).CurrentException, facts);
                        var pinned = dump.Runtime.EnumerateHandles().Where(h => h.IsPinned).Select(h => h.Object.Address).ToHashSet();
                        Assert.All(thumbnails, t => Assert.Contains(t.Address, pinned));
                    }

                    break;
                }

            case "native-memory-leak":
                {
                    // Every lost buffer is in the dump, written by the decoder, and outside the managed heap.
                    var buffers = facts["leakedBuffers"]!.AsArray().Select(b => ulong.Parse(b!.GetValue<string>().AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToList();
                    int bufferBytes = facts["bufferBytes"]!.GetValue<int>();
                    Assert.Equal(facts["leakedBytes"]!.GetValue<long>(), (long)buffers.Count * bufferBytes);
                    byte fill = facts["fill"]!.GetValue<byte>();
                    byte[] page = new byte[4096];
                    foreach (ulong buffer in buffers)
                    {
                        Assert.DoesNotContain(dump.Heap.Segments, s => s.CommittedMemory.Contains(buffer));
                        for (ulong offset = 0; offset < (ulong)bufferBytes; offset += (ulong)(bufferBytes / 4))
                        {
                            Assert.Equal(page.Length, dump.Runtime.DataTarget.DataReader.Read(buffer + offset, page));
                            Assert.All(page, b => Assert.Equal(fill, b));
                        }
                    }

                    break;
                }

            case "parked-threads":
                {
                    string method = facts["threadMethod"]!.GetValue<string>();
                    var parked = dump.Runtime.Threads.Where(t => t.IsAlive && OpenDump.Frames(t).Contains(method)).ToList();
                    Assert.Equal(facts["connectionThreads"]!.GetValue<int>(), parked.Count);
                    Assert.All(parked, t => Assert.Empty(dump.LockWaits(t)));
                    break;
                }

            case "in-flight-work-set":
                {
                    var run = facts["thread"]!;
                    var thread = dump.Thread(run["managedThreadId"]!.GetValue<int>());
                    Assert.Contains(run["method"]!.GetValue<string>(), OpenDump.Frames(thread));

                    // The pages are most of the heap, and only the reconciliation's stack holds them.
                    int pages = facts["pages"]!.GetValue<int>();
                    string pageType = facts["pageType"]!.GetValue<string>();
                    Assert.Equal(pages, dump.Objects(pageType).Count());
                    Assert.All(dump.ReferrerTypes(pageType), t => Assert.Equal($"{pageType}[]", t.Name));
                    AssertOnlyStackHolds(dump, $"{pageType}[]");
                    long pageBytes = (long)pages * facts["pageBytes"]!.GetValue<int>();
                    long heapBytes = dump.Heap.EnumerateObjects().Where(o => o.IsValid && !o.IsFree).Sum(o => (long)o.Size);
                    Assert.True(pageBytes * 2 > heapBytes, $"the pages take {pageBytes:N0} of {heapBytes:N0} heap bytes");
                    break;
                }

            case "unobserved-task-exception":
                {
                    // The kept sends: faulted, with the labelled exception, and not observed.
                    var kept = TaskFaults(dump.StaticObject(facts["keptIn"]!.GetValue<string>()));
                    Assert.Equal(facts["keptFaulted"]!.GetValue<int>(), kept.Count);
                    Assert.All(kept, f => Assert.Equal((true, false, facts["exceptionType"]!.GetValue<string>()), (f.Faulted, f.Handled, f.ExceptionType)));
                    Assert.Equal(facts["keptFaulted"]!.GetValue<int>() + facts["droppedFaulted"]!.GetValue<int>(), dump.AsyncStateMachines(facts["faultedMethod"]!.GetValue<string>()).Count());
                    break;
                }

            case "observed-task-failures":
                {
                    var attempts = TaskFaults(dump.StaticObject(facts["attemptsIn"]!.GetValue<string>()));
                    Assert.Equal(facts["observedFaulted"]!.GetValue<int>(), attempts.Count(f => f is { Faulted: true, Handled: true }));
                    Assert.Equal(facts["canceled"]!.GetValue<int>(), attempts.Count(f => f is { Faulted: false, ExceptionType: null }));
                    Assert.DoesNotContain(attempts, f => f is { Faulted: true, Handled: false });

                    // The near misses: pending WhenAll tasks keep faulted tasks whose exceptions nothing has observed yet. One
                    // keeps its single faulted task, one keeps its two faulted tasks in a list, and the one with results
                    // keeps every task it waits for in an array.
                    (bool, bool, string?) refused = (true, false, typeof(InvalidOperationException).FullName);
                    ClrObject batch = dump.StaticObject(facts["pendingBatch"]!.GetValue<string>());
                    ClrObject retries = dump.StaticObject(facts["pendingRetries"]!.GetValue<string>());
                    ClrObject counts = dump.StaticObject(facts["pendingCounts"]!.GetValue<string>());
                    Assert.All([batch, retries, counts], b => Assert.Equal(0, b.ReadField<int>("m_stateFlags") & 0x1600000));
                    Assert.Equal(refused, TaskFault(batch.ReadObjectField("m_stateObject")));
                    Assert.Equal([refused, refused], TaskFaults(retries.ReadObjectField("m_stateObject")));
                    ClrArray waited = counts.ReadObjectField("m_tasks").AsArray();
                    Assert.Equal([refused, (false, false, null)], Enumerable.Range(0, waited.Length).Select(i => TaskFault(waited.GetObjectValue(i))));
                    Assert.Equal(4, facts["heldByPendingBatches"]!.GetValue<int>());
                    break;
                }

            case "timer-leak":
            case "timer-leak-callbacks":
                {
                    // A full garbage collection ran before the dump, so only the timers keep these objects alive.
                    foreach (string group in facts.Select(static fact => fact.Key).Where(static key => key.EndsWith("Callback", StringComparison.Ordinal)).Select(static key => key[..^"Callback".Length]))
                    {
                        Assert.Equal(facts[$"{group}s"]!.GetValue<int>(), dump.Objects(facts[$"{group}Type"]!.GetValue<string>()).Count());
                    }

                    break;
                }

            case "timers-in-use":
                {
                    // The pinned watchers are all the watchers left: the ones closed after use were collected.
                    int pinned = facts["pinned"]!.GetValue<int>();
                    Assert.Equal(pinned, dump.StaticObject(facts["pinnedIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(pinned, dump.Objects(facts["watcherType"]!.GetValue<string>()).Count());
                    Assert.Equal(facts["reminders"]!.GetValue<int>(), dump.Objects(facts["reminderType"]!.GetValue<string>()).Count());
                    Assert.Equal(facts["janitors"]!.GetValue<int>(), dump.StaticObject(facts["janitorsIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(facts["connections"]!.GetValue<int>(), dump.StaticObject(facts["connectionsIn"]!.GetValue<string>()).ReadField<int>("_size"));

                    // The schedulers keep the timers; the jobs and folders are still alive through their callbacks.
                    int jobs = facts["jobs"]!.GetValue<int>();
                    Assert.Equal(jobs, dump.StaticObject(facts["jobTimersIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(jobs, dump.Objects(facts["jobType"]!.GetValue<string>()).Count());
                    int syncs = facts["syncs"]!.GetValue<int>();
                    Assert.Equal(syncs, dump.StaticObject(facts["syncTimersIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(syncs, dump.Objects(facts["syncType"]!.GetValue<string>()).Count());
                    Assert.Single(dump.Objects(facts["feedReaderType"]!.GetValue<string>()));

                    // Dropped, but the registry keeps the jobs' timers and the bus the relays' callbacks.
                    int cleanups = facts["cleanups"]!.GetValue<int>();
                    Assert.Equal(cleanups, dump.StaticObject(facts["cleanupTimersIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(cleanups, dump.Objects(facts["cleanupType"]!.GetValue<string>()).Count());
                    int relays = facts["relays"]!.GetValue<int>();
                    Assert.Equal(relays, dump.StaticObject(facts["relayCallbacksIn"]!.GetValue<string>()).ReadField<int>("_size"));
                    Assert.Equal(relays, dump.Objects(facts["relayType"]!.GetValue<string>()).Count());
                    Assert.True(dump.StaticObject(facts["tailerIn"]!.GetValue<string>()).IsValid);
                    break;
                }

            default:
                Assert.Fail($"No label check for scenario '{corpusCase.Scenario}'. Every scenario needs one.");
                break;
        }
    }

    /// <summary>The state of each task in a <c>List&lt;Task&gt;</c>, as <see cref="TaskFault"/> reads it.</summary>
    private static List<(bool Faulted, bool Handled, string? ExceptionType)> TaskFaults(ClrObject tasks)
    {
        ClrArray items = tasks.ReadObjectField("_items").AsArray();
        return [.. Enumerable.Range(0, tasks.ReadField<int>("_size")).Select(i => TaskFault(items.GetObjectValue(i)))];
    }

    /// <summary>
    /// Whether a task faulted, whether its exception holder is marked handled, and the type of the first exception it holds
    /// (null when it holds none, as for a canceled task).
    /// </summary>
    private static (bool Faulted, bool Handled, string? ExceptionType) TaskFault(ClrObject task)
    {
        bool faulted = (task.ReadField<int>("m_stateFlags") & 0x200000) != 0;
        ClrObject properties = task.ReadObjectField("m_contingentProperties");
        ClrObject holder = properties.IsNull ? default : properties.ReadObjectField("m_exceptionsHolder");
        if (holder.IsNull)
        {
            return (faulted, false, null);
        }

        ClrObject exceptions = holder.ReadObjectField("m_faultExceptions");
        string? type = exceptions.IsNull ? null : exceptions.ReadObjectField("_items").AsArray().GetObjectValue(0).ReadObjectField("_exception").Type?.Name;
        return (faulted, holder.ReadField<bool>("m_isHandled"), type);
    }

    /// <summary>
    /// The synchronization context of a thread, from its <c>Thread</c> object, the one that points to the runtime's
    /// thread: <c>_synchronizationContext</c> on .NET, <c>m_ExecutionContext._syncContext</c> on .NET Framework; null
    /// when it has none.
    /// </summary>
    private static ClrObject? SynchronizationContextOf(OpenDump dump, int managedThreadId)
    {
        bool framework = dump.RuntimeMajorVersion < 5;
        var native = (nint)dump.Thread(managedThreadId).Address;
        ClrObject thread = Assert.Single(dump.Objects("System.Threading.Thread"), t => t.ReadField<nint>(framework ? "DONT_USE_InternalThread" : "_DONT_USE_InternalThread") == native);
        ClrObject context = framework
            ? thread.ReadObjectField("m_ExecutionContext") is { IsNull: false } executionContext ? executionContext.ReadObjectField("_syncContext") : default
            : thread.ReadObjectField("_synchronizationContext");
        return context.IsNull ? null : context;
    }

    /// <summary>The number of callbacks queued to a Windows Forms synchronization context, on its marshaling control.</summary>
    private static int QueuedToWindowsForms(ClrObject context)
    {
        ClrObject control = ReadObjectField(context, "_controlToSendTo", "controlToSendTo");
        return ReadObjectField(control, "_threadCallbackList", "threadCallbackList").ReadField<int>("_size");

        // The fields have no underscore on .NET Framework.
        static ClrObject ReadObjectField(ClrObject obj, string name, string frameworkName) =>
            obj.ReadObjectField(obj.Type!.GetFieldByName(name) is not null ? name : frameworkName);
    }

    /// <summary>Asserts that the labelled threads wait for each other's locks in the labelled order, each for the next.</summary>
    private static void AssertDeadlock(OpenDump dump, JsonObject facts)
    {
        string lockType = facts["lockType"]!.GetValue<string>();
        string blockingMethod = facts["blockingMethod"]!.GetValue<string>();
        var threads = facts["threads"]!.AsArray().Select(t => dump.Thread(t!["managedThreadId"]!.GetValue<int>())).ToList();
        Assert.All(threads, t => Assert.Contains(blockingMethod, OpenDump.Frames(t)));

        for (int i = 0; i < threads.Count; i++)
        {
            AssertWaitsFor(dump, threads[i], threads[(i + 1) % threads.Count].ManagedThreadId, lockType);
        }
    }

    /// <summary>Asserts that an exception has the labelled type and that its stack trace contains the labelled thrower.</summary>
    private static ClrException AssertException(ClrException? exception, JsonObject facts)
    {
        Assert.NotNull(exception);
        Assert.Equal(facts["exceptionType"]!.GetValue<string>(), exception.Type.Name);
        Assert.Contains(facts["throwingMethod"]!.GetValue<string>(), OpenDump.Frames(exception.StackTrace));
        return exception;
    }

    /// <summary>
    /// Asserts that <paramref name="thread"/> waits for a lock of <paramref name="lockType"/> that only <paramref name="ownerId"/>
    /// owns. A <c>System.Threading.Lock</c> records its owner in itself. <c>lock</c> on any other object records it in a sync
    /// block up to .NET 10 and in a <c>System.Threading.Lock</c> from .NET 11; on Windows, ClrMD also reports the .NET 11
    /// object's sync block as held, so one lock can appear through both.
    /// </summary>
    private static void AssertWaitsFor(OpenDump dump, ClrThread thread, int ownerId, string lockType)
    {
        var waits = dump.LockWaits(thread);
        Assert.Equal([ownerId], waits.Select(w => w.OwnerManagedThreadId).Distinct());
        var mechanism = lockType == typeof(Lock).FullName || dump.RuntimeMajorVersion >= 11 ? LockMechanism.Lock : LockMechanism.SyncBlock;
        Assert.Contains(waits, w => w.Mechanism == mechanism);
        Assert.All(
            waits.Where(w => w.Mechanism == LockMechanism.SyncBlock),
            w => Assert.Equal(lockType, dump.Heap.GetObject(w.LockAddress).Type?.Name));
    }

    /// <summary>Asserts that only delegates reference the objects of <paramref name="type"/>: an event is all that keeps them alive.</summary>
    private static void AssertOnlyDelegatesReference(OpenDump dump, string type) =>
        Assert.All(dump.ReferrerTypes(type), t => Assert.True(OpenDump.IsDelegate(t), $"{t.Name} references a {type}"));

    /// <summary>
    /// The single object of <paramref name="type"/>, checked to have survived a collection although no object and no GC
    /// handle references it: only a thread's stack can keep it alive. ClrMD's stack roots are not used for this, because
    /// on Windows they miss some locals of a waiting .NET 10 thread.
    /// </summary>
    private static ClrObject AssertOnlyStackHolds(OpenDump dump, string type)
    {
        ClrObject obj = Assert.Single(dump.Objects(type));
        Assert.Empty(dump.ReferrerTypes(type));
        Assert.DoesNotContain(dump.Runtime.EnumerateHandles(), h => h.Object.Address == obj.Address);
        Generation? generation = dump.Heap.GetSegmentByAddress(obj.Address)?.GetGeneration(obj.Address);
        Assert.True(generation is Generation.Generation1 or Generation.Generation2, $"the {type} is in {generation}, so no collection kept it");
        return obj;
    }

    private static int AssertQueuedForFinalization(OpenDump dump, string type, int minimum)
    {
        int queued = dump.Heap.EnumerateFinalizerRoots().Count(r => r.Object.Type?.Name == type);
        Assert.True(queued >= minimum, $"only {queued} {type} objects are ready for finalization");
        return queued;
    }

    /// <summary>The arrays of the labelled type and size, each checked to be on the large object heap.</summary>
    private static List<ClrObject> LargeArrays(OpenDump dump, JsonObject facts)
    {
        long bytes = facts["arrayBytes"]!.GetValue<long>();
        var arrays = dump.Objects(facts["arrayType"]!.GetValue<string>()).Where(o => (long)o.AsArray().Length * o.Type!.ComponentSize == bytes).ToList();
        Assert.All(arrays, a => Assert.Equal(GCSegmentKind.Large, dump.Heap.GetSegmentByAddress(a.Address)?.Kind));
        return arrays;
    }
}
