// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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

        var summary = DumpInspector.Summarize(corpusCase.DumpPath);

        var runtime = Assert.Single(summary.Runtimes);
        Assert.Null(runtime.Error);
        Assert.Equal(RuntimeKind.Core, runtime.Kind);
        Assert.True(runtime.Dac is { Verified: true }, $"DAC not verified: {string.Join(" ", runtime.DacNotes)}");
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

                    if (corpusCase.RuntimeMajorVersion >= 11)
                    {
                        AssertLockCycle(dump, threads);
                    }
                    else
                    {
                        AssertSyncBlockDeadlock(dump, lockType, threads);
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
                    string blockedType = facts["blockedType"]!.GetValue<string>();
                    int queued = dump.Heap.EnumerateFinalizerRoots().Count(r => r.Object.Type?.Name == blockedType);
                    Assert.True(queued >= facts["minimumQueued"]!.GetValue<int>(), $"only {queued} objects are ready for finalization");
                    break;
                }

            case "large-object-cache":
                {
                    long bytes = facts["arrayBytes"]!.GetValue<long>();
                    var arrays = dump.Objects(facts["arrayType"]!.GetValue<string>())
                        .Where(o => o.AsArray().Length == bytes)
                        .ToList();
                    Assert.True(arrays.Count >= facts["minimumCount"]!.GetValue<int>(), $"only {arrays.Count} arrays of {bytes} bytes");
                    Assert.All(arrays, a => Assert.Equal(GCSegmentKind.Large, dump.Heap.GetSegmentByAddress(a.Address)?.Kind));
                    break;
                }

            default:
                Assert.Fail($"No label check for scenario '{corpusCase.Scenario}'. Every scenario needs one.");
                break;
        }
    }

    /// <summary>
    /// .NET 10 and earlier: a contended <c>lock</c> statement inflates to a sync block that records its owner.
    /// Each lock object is held by one deadlocked thread while the other waits for it.
    /// </summary>
    private static void AssertSyncBlockDeadlock(OpenDump dump, string lockType, List<ClrThread> threads)
    {
        var held = dump.Heap.EnumerateSyncBlocks()
            .Where(s => s.IsMonitorHeld && dump.Heap.GetObject(s.Object).Type?.Name == lockType)
            .ToList();
        Assert.Equal(2, held.Count);
        Assert.Equal(threads.Select(t => t.Address).Order(), held.Select(s => s.HoldingThreadAddress).Order());
        Assert.All(held, s => Assert.True(s.WaitingThreadCount >= 1));
    }

    /// <summary>
    /// .NET 11: <c>Monitor</c> is backed by a managed <c>System.Threading.Lock</c> per locked object, and ClrMD 4.2
    /// reports no sync blocks. The owner is <c>Lock._owningThreadId</c>; the lock a thread waits for is on its stack.
    /// The two threads must form a wait-for cycle.
    /// </summary>
    private static void AssertLockCycle(OpenDump dump, List<ClrThread> threads)
    {
        int OwnerOfLockWaitedOnBy(ClrThread thread)
        {
            var owners = thread.EnumerateStackRoots()
                .Select(r => r.Object)
                .Where(o => o.Type?.Name == "System.Threading.Lock")
                .Select(o => o.ReadField<int>("_owningThreadId"))
                .Where(owner => owner != 0 && owner != thread.ManagedThreadId)
                .Distinct()
                .ToList();
            return Assert.Single(owners);
        }

        Assert.Equal(threads[1].ManagedThreadId, OwnerOfLockWaitedOnBy(threads[0]));
        Assert.Equal(threads[0].ManagedThreadId, OwnerOfLockWaitedOnBy(threads[1]));
    }
}
