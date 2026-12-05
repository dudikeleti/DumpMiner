// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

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
        "memory-leak", "memory-growth", "large-retention", "blocked-finalizer", "finalizer-backlog",
    ];

    private static readonly HashSet<string> SubjectKinds = ["thread", "type", "method", "field", "object", "module"];

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void DumpInspector_opens_the_runtime_with_a_verified_dac(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        var summary = DumpInspector.Summarize(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);

        var runtime = Assert.Single(summary.Runtimes);
        Assert.Null(runtime.Error);
        Assert.Equal(RuntimeKind.Core, runtime.Kind);
        Assert.True(runtime.Dac is { Verification: DacVerification.BuildIdentity }, $"DAC not verified: {string.Join(" ", runtime.DacNotes)}");
        Assert.True(runtime.Threads > 0);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Labels_use_known_problems_and_subject_kinds(string id)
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
        Assert.All(all.SelectMany(f => f.Subjects), s => Assert.Contains(s.Kind, SubjectKinds));
        Assert.All(expected, f => Assert.NotEmpty(f.Subjects));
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
                    ClrException exception = Assert.IsType<ClrException>(thread.CurrentException);
                    Assert.Equal(facts["exceptionType"]!.GetValue<string>(), exception.Type.Name);
                    string thrower = facts["throwingMethod"]!.GetValue<string>();
                    Assert.Contains(exception.StackTrace, f => f.Method is { } m && $"{m.Type.Name}.{m.Name}" == thrower);
                    break;
                }

            case "deadlock":
                {
                    string lockType = facts["lockType"]!.GetValue<string>();
                    string blockingMethod = facts["blockingMethod"]!.GetValue<string>();
                    var threads = facts["threads"]!.AsArray().Select(t => dump.Thread(t!["managedThreadId"]!.GetValue<int>())).ToList();
                    Assert.All(threads, t => Assert.Contains(blockingMethod, OpenDump.Frames(t)));

                    for (int i = 0; i < threads.Count; i++)
                    {
                        AssertWaitsFor(dump, corpusCase, threads[i], threads[(i + 1) % threads.Count].ManagedThreadId, lockType);
                    }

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
                        AssertWaitsFor(dump, corpusCase, thread, ownerThread.ManagedThreadId, lockType);
                    }

                    break;
                }

            case "sync-over-async":
                {
                    string blockingMethod = facts["blockingMethod"]!.GetValue<string>();
                    int blocked = dump.Runtime.Threads.Count(t => OpenDump.Frames(t).Contains(blockingMethod));
                    Assert.True(blocked >= facts["minimumBlockedThreads"]!.GetValue<int>(), $"only {blocked} threads are blocked in {blockingMethod}");
                    break;
                }

            case "event-handler-leak":
                Assert.Equal(
                    facts["leakedCount"]!.GetValue<int>(),
                    dump.Objects(facts["leakedType"]!.GetValue<string>()).Count());
                break;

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

            case "large-object-cache":
                {
                    var arrays = LargeArrays(dump, facts);
                    Assert.True(arrays.Count >= facts["minimumCount"]!.GetValue<int>(), $"only {arrays.Count} large arrays");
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

            default:
                Assert.Fail($"No label check for scenario '{corpusCase.Scenario}'. Every scenario needs one.");
                break;
        }
    }

    /// <summary>
    /// Asserts that <paramref name="thread"/> waits for a lock of <paramref name="lockType"/> that only <paramref name="ownerId"/>
    /// owns. <c>lock</c> on an ordinary object records its owner in a sync block up to .NET 10 and in a
    /// <c>System.Threading.Lock</c> from .NET 11; on Windows, ClrMD also reports the .NET 11 object's sync block as held,
    /// so one lock can appear through both.
    /// </summary>
    private static void AssertWaitsFor(OpenDump dump, CorpusCase corpusCase, ClrThread thread, int ownerId, string lockType)
    {
        var waits = dump.LockWaits(thread);
        Assert.Equal([ownerId], waits.Select(w => w.OwnerManagedThreadId).Distinct());
        Assert.Contains(waits, w => w.Mechanism == (corpusCase.RuntimeMajorVersion >= 11 ? LockMechanism.Lock : LockMechanism.SyncBlock));
        Assert.All(
            waits.Where(w => w.Mechanism == LockMechanism.SyncBlock),
            w => Assert.Equal(lockType, dump.Heap.GetObject(w.LockAddress).Type?.Name));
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
        var arrays = dump.Objects(facts["arrayType"]!.GetValue<string>()).Where(o => o.AsArray().Length == bytes).ToList();
        Assert.All(arrays, a => Assert.Equal(GCSegmentKind.Large, dump.Heap.GetSegmentByAddress(a.Address)?.Kind));
        return arrays;
    }
}
