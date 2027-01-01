// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// What the analysis says of a dump that opens although a part of the process's memory is lost: that it is damaged, never that
/// a problem is not there, and of one that it finds, what the lost part may have to do with it. That no whole dump is called
/// damaged is what <see cref="AnalysisTests"/> shows on every dump of the corpus: every check of those decides.
/// </summary>
public sealed class DamagedMemoryTests
{
    private const ulong PageSize = 0x1000;

    // The first words of a method table, which lead to its base type, its module and its class.
    private const int MethodTableWords = 8;

    public static TheoryData<string> SubscribersInUse => Cases("event-subscribers-in-use");

    public static TheoryData<string> Leaks => Cases("event-handler-leak");

    public static TheoryData<string> Comparisons => Cases("crash-comparisons-release");

    /// <summary>The heap is made of several, one for each processor.</summary>
    public static TheoryData<string> ServerHeaps => Cases("event-handler-leak-server-gc");

    public static TheoryData<string> Crashes => Cases("fail-fast");

    /// <summary>An exception that no code caught ended the process, with the signal of an abort.</summary>
    public static TheoryData<string> UnhandledExceptions => Cases("wrong-cast-crash");

    public static TheoryData<string> Deadlocks => Cases("deadlock");

    /// <summary>Async calls wait for locks that threads and other calls hold.</summary>
    public static TheoryData<string> HeldLocks => Cases("async-busy-locks");

    /// <summary>Work waits in the thread pool's queues, and the pool's threads are blocked.</summary>
    public static TheoryData<string> BusyPools => [.. CorpusCase.IdsOf("sync-over-async"), .. CorpusCase.IdsOf("sleeping-pool")];

    public static TheoryData<string> RunningTimers => Cases("timer-leak");

    /// <summary>Threads of the pool wait for tasks that need one.</summary>
    public static TheoryData<string> BlockedPools => Cases("sync-over-async");

    /// <summary>The records of a type's methods start with the address of its method table, and the first method's behind three words.</summary>
    public static TheoryData<string, ulong> PartsOfMethods => [.. CorpusCase.IdsOf("deadlock").SelectMany(static id => ((ulong[])[0, 3 * sizeof(ulong)]).Select(offset => (id, offset)))];

    /// <summary>Threads wait for a lock that is an object of its own, with no monitor.</summary>
    public static TheoryData<string> WriterLocks => Cases("writer-lock-contention");

    /// <summary>The owner of a lock waits for tasks that need it.</summary>
    public static TheoryData<string> LocksAcrossTasks => Cases("deadlock-lock-and-tasks");

    /// <summary>An exception that has a cause ended the process.</summary>
    public static TheoryData<string> CrashesWithACause => Cases("static-constructor-crash");

    /// <summary>The runtime raised the exception inside a call to native code, whose library it did not find.</summary>
    public static TheoryData<string> CrashesInACall => Cases("missing-library-crash");

    /// <summary>What was null, and the code that left it so, are found from the stack of an exception, in the second from that of its cause.</summary>
    public static TheoryData<string, string> CrashesForAValue =>
    [
        .. CorpusCase.IdsOf("imported-order-crash").Select(static id => (id, "_stackTrace")),
        .. CorpusCase.IdsOf("failed-tasks-crash").Select(static id => (id, "_innerException")),
    ];

    public static TheoryData<string> FailedTasks => Cases("failed-tasks-crash");

    public static TheoryData<string> LargeTables => Cases("large-hash-tables");

    public static TheoryData<string> ManyThreads => Cases("parked-threads");

    /// <summary>Threads of a library, too few for a finding if the program still had what they work for.</summary>
    public static TheoryData<string> DroppedThreads => Cases("undisposed-schedulers");

    /// <summary>What is kept is in arrays, one of them of structs.</summary>
    public static TheoryData<string> KeptArrays => Cases("generic-static-caches");

    /// <summary>A collection ran right before the dump, so the threads have taken little memory since.</summary>
    public static TheoryData<string> CollectedHeaps => Cases("finalizer-touched-cache");

    /// <summary>A thread makes short strings all the time.</summary>
    public static TheoryData<string> BusyAllocators => Cases("colliding-hash-methods");

    /// <summary>More than 10,000 objects wait for their finalizers.</summary>
    public static TheoryData<string> FinalizerBacklogs => Cases("blocked-finalizer");

    // What is told from the stacks: a deadlock, a journal that only a variable of Main holds, subscribers that a thread still
    // works with, and calls that a thread is about to complete.
    private static readonly string[] ToldFromStacks = ["deadlock", "journal-in-main", "event-subscribers-in-use", "async-waits"];

    /// <summary>Each case that is told from the stacks, once without them and once with zeros in their place.</summary>
    public static TheoryData<string, bool> WhatStacksTell
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (string id in ToldFromStacks.SelectMany(CorpusCase.IdsOf))
            {
                data.Add(id, false);
                data.Add(id, true);
            }

            return data;
        }
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Cases of each rule that reads the program's code for more than the names of methods, with each table of names.</summary>
    public static TheoryData<string, TableIndex> ReadersOfCode
    {
        get
        {
            string[] scenarios =
            [
                "never-emptied-tables", "replaced-tables", "repeating-work-in-use", "timer-leak-loops", "deadlock-through-signals", "semaphore-workers",
                "assemblies-loaded-again", "unhandled-exception",
            ];
            var data = new TheoryData<string, TableIndex>();
            foreach (string id in scenarios.SelectMany(CorpusCase.IdsOf))
            {
                foreach (TableIndex table in (ReadOnlySpan<TableIndex>)[TableIndex.TypeDef, TableIndex.Field, TableIndex.MethodDef, TableIndex.MemberRef])
                {
                    data.Add(id, table);
                }
            }

            return data;
        }
    }

    private static TheoryData<string> Cases(string scenario) => [.. CorpusCase.IdsOf(scenario)];

    /// <summary>
    /// 1,000 lines are in a static list, and the objects that color them listen to a static event as well. Without the pages of
    /// the list the event alone leads to these, which is what a leak looks like. The finding says that it may not be one.
    /// </summary>
    [Theory]
    [MemberData(nameof(SubscribersInUse))]
    public void What_a_lost_part_of_the_heap_held_is_not_surely_a_leak(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");
        var corpusCase = CorpusCase.Load(id);
        (ulong Start, ulong End) pages;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrObject lines = dump.StaticObject(corpusCase.Facts["lines"]!.GetValue<string>()).ReadObjectField("_items");
            pages = PagesOf(lines.Address, lines.Address + lines.Size);
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Zero(copy, pages.Start, pages.End));

        Assert.Equal(AnalysisStatus.Partial, report.Status);
        Finding leak = Assert.Single(report.Findings);
        Assert.Equal(("DM0100", Confidence.Low), (leak.RuleId, leak.Confidence));
        Assert.Matches("The dump is damaged: in [0-9.]+ KiB of its heap no object can be read, .+ What was lost, such as another reference, can change this finding[.]$", leak.Doubt);
        Assert.All(
            report.Rules.Where(static r => r is { Cost: RuleCost.Heap, RuleId: not "DM0100" } && r.ReasonCode != OutcomeReason.RuntimeNotSupported),
            static r => Assert.Equal((r.RuleId, RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (r.RuleId, r.Outcome, r.ReasonCode)));
        Assert.StartsWith("Likely cause, not proven: ", report.Verdict.Text, StringComparison.Ordinal);
        Assert.Contains("part of the dump is damaged", report.Verdict.Text, StringComparison.Ordinal);
        Assert.Contains("copy the dump file again", report.Verdict.Text, StringComparison.Ordinal);
    }

    /// <summary>How many objects of a type lack a value is not known where some of the objects are lost.</summary>
    [Theory]
    [MemberData(nameof(Comparisons))]
    public void Objects_are_not_compared_when_some_of_the_heap_is_lost(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");
        var corpusCase = CorpusCase.Load(id);
        (ulong Start, ulong End) pages;
        using (OpenDump dump = corpusCase.Open())
        {
            ulong[] objects = [.. dump.Runtime.Heap.Segments.MaxBy(static s => s.ObjectRange.Length)!.EnumerateObjects().Select(static o => o.Address)];
            ulong middle = objects[objects.Length / 2];
            pages = PagesOf(middle, middle + PageSize);
        }

        Assert.Equal(RuleOutcome.Found, Comparison(AnalysisOf(corpusCase.DumpPath, corpusCase)).Outcome);

        RuleRun damaged = Comparison(Analyze(corpusCase, copy => DumpMemory.Zero(copy, pages.Start, pages.End)));

        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (damaged.Outcome, damaged.ReasonCode));

        static RuleRun Comparison(AnalysisReport report) => report.Rules.Single(static r => r.RuleId == "DM0015");
    }

    /// <summary>
    /// What is left of such a heap is listed and counted, by every command that reads the heap, as a part of it. A comparison
    /// leaves the dump out: what it lost would look like a drop, and like growth in the dump after it.
    /// </summary>
    [Theory]
    [MemberData(nameof(SubscribersInUse))]
    public void Numbers_of_a_heap_that_lost_a_part_say_so(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");
        var corpusCase = CorpusCase.Load(id);
        (ulong Start, ulong End) pages;
        ulong list;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrObject lines = dump.StaticObject(corpusCase.Facts["lines"]!.GetValue<string>());
            list = lines.Address;
            ClrObject items = lines.ReadObjectField("_items");
            pages = (PagesOf(items.Address, items.Address).End, PagesOf(items.Address, items.Address + items.Size).End);
        }

        long whole = 0;
        ulong[] live;
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation))
        {
            live = Live(session);
            foreach ((string report, AnalysisStatus status, OutcomeReason? reason, long? objects) in Reports(session, list))
            {
                Assert.Equal((report, AnalysisStatus.Complete, null), (report, status, reason));
                whole = Math.Max(whole, objects ?? 0);
            }

            using var measurements = new HeapMeasurements(session);
            Assert.Equal(whole, measurements.Census(owners: false, Cancellation).Heap?.Objects);
        }

        long? left = null;
        OnDamaged(corpusCase, copy => DumpMemory.Zero(copy, pages.Start, pages.End), copy =>
        {
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            foreach ((string report, AnalysisStatus status, OutcomeReason? reason, long? objects) in Reports(session, list))
            {
                Assert.Equal((report, AnalysisStatus.Partial, OutcomeReason.DumpDamaged), (report, status, reason));
                Assert.Equal((report, left ??= objects), (report, objects ?? left));
            }

            Assert.InRange(left!.Value, 1, whole - 1);

            // What only the lost part held is still there, and nothing says that it is garbage.
            ulong orphan = live.Except(Live(session)).First(address => session.Runtime!.Heap.GetObject(address).IsValid);
            RootPathReport paths = RootIndex.Find(session, orphan, new RootPathOptions(), Cancellation);
            Assert.Equal((null, 0), (paths.Live, paths.Roots?.Total));
            Assert.Null(RootIndex.FindReferrers(session, orphan, new ReferrerOptions(), Cancellation).Live);
            Assert.Null(ObjectReport.Read(session, orphan, new ObjectOptions { Retained = true }, Cancellation).Retained);
            Assert.Contains(AsyncSnapshot.Take(session, Cancellation).Report(new AsyncOptions()).Notes, static n => n.StartsWith("Whether each call can still go on was not checked, because the dump is damaged: ", StringComparison.Ordinal));
            foreach (bool owners in (bool[])[false, true])
            {
                using var measurements = new HeapMeasurements(session);
                HeapCensus census = measurements.Census(owners, Cancellation);
                Assert.Equal((null, NotComparedReason.DumpDamaged), (census.Heap, census.Reason));
                Assert.StartsWith("It was not compared because the dump is damaged: in ", census.Note, StringComparison.Ordinal);
                Assert.Contains(" To compare it, copy the dump file again ", census.Note, StringComparison.Ordinal);
            }

            return true;
        });
    }

    /// <summary>
    /// A thread that is stopped while it makes an object leaves a small gap right before the memory it took for its next ones. A
    /// lost part there looks the same in a small heap, but a handle still refers to what it held.
    /// </summary>
    [Theory]
    [MemberData(nameof(CollectedHeaps))]
    public void A_lost_part_before_the_memory_that_a_thread_takes_from_is_no_object_in_the_making(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");
        var corpusCase = CorpusCase.Load(id);
        (ulong Start, ulong End) pages;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrHeap heap = dump.Runtime.Heap;
            ulong[] handles = [.. dump.Runtime.EnumerateHandles().Select(static h => h.Object.Address)];
            pages = heap.EnumerateAllocationContexts()
                .Select(c => (Start: PagesOf(heap.GetSegmentByAddress(c.Start)!.ObjectRange.Start, c.Start).Start + PageSize, End: c.Start & ~(PageSize - 1)))
                .FirstOrDefault(p => p.End > p.Start && p.End - p.Start < 80_000 && handles.Any(h => h >= p.Start && h < p.End));
        }

        Assert.SkipWhen(pages == default, "No thread of this dump takes memory right after less than 80,000 bytes of objects that a handle refers to.");

        TypeReport report = OnDamaged(corpusCase, copy => DumpMemory.Zero(copy, pages.Start, pages.End), copy =>
        {
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            return TypeReport.Read(session, new TypeOptions(), Cancellation);
        });

        Assert.Equal((AnalysisStatus.Partial, OutcomeReason.DumpDamaged), (report.Status, report.ReasonCode));
    }

    /// <summary>
    /// A dump can catch a thread that has written the type of a string and not yet its length. What the thread holds is then where the
    /// memory starts that it takes for its next objects, and a walk of the heap finds no object there. Nothing is lost.
    /// </summary>
    [Theory]
    [MemberData(nameof(BusyAllocators))]
    public void A_string_that_a_thread_is_still_making_is_no_damage(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong next, type, slot;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrHeap heap = dump.Runtime.Heap;
            next = heap.EnumerateAllocationContexts().First().Start;
            type = heap.StringType.MethodTable;
            slot = dump.Runtime.Threads.SelectMany(static t => t.EnumerateStackRoots()).First(static r => r is { IsInterior: false, Address: not 0, Object.Type.IsString: true }).Address;
        }

        Assert.Equal(Outcomes(static _ => { }), Outcomes(copy =>
        {
            DumpMemory.Write(copy, next, type);
            DumpMemory.Write(copy, slot, next);
        }));

        (AnalysisStatus Status, string Rules) Outcomes(Action<string> change)
        {
            AnalysisReport report = Analyze(corpusCase, change);
            return (report.Status, string.Join(", ", report.Rules.Select(static r => $"{r.RuleId} {r.Outcome} {r.ReasonCode}")));
        }
    }

    private static ulong[] Live(DumpSession session)
    {
        var graph = new HeapGraph(session.Runtime!, Cancellation, session: session);
        return [.. session.Runtime!.Heap.EnumerateObjects(carefully: true).Select(static o => o.Address).Where(graph.IsLive)];
    }

    /// <summary>What each report that reads the heap says of itself, with the number of live objects of those that count them.</summary>
    private static IEnumerable<(string Report, AnalysisStatus Status, OutcomeReason? Reason, long? Objects)> Reports(DumpSession session, ulong address)
    {
        using var measurements = new HeapMeasurements(session);
        TypeReport types = measurements.Types(new TypeOptions(), Cancellation);
        yield return ("types", types.Status, types.ReasonCode, types.Heap?.LiveObjects);
        StringReport strings = measurements.Strings(new StringOptions(), Cancellation);
        yield return ("strings", strings.Status, strings.ReasonCode, strings.Heap?.LiveObjects);
        ObjectListReport objects = measurements.Objects(new ObjectListOptions { Type = "System.String" }, Cancellation);
        yield return ("objects", objects.Status, objects.ReasonCode, objects.Heap?.LiveObjects);
        FieldListReport fields = measurements.Fields(new FieldListOptions { Type = "System.String" }, Cancellation);
        yield return ("fields", fields.Status, fields.ReasonCode, null);
        HeapQueryReport query = measurements.Query(new HeapQuery { From = new HeapQuerySource { Type = "System.String" }, GroupBy = ["length()"] }, new HeapQueryOptions(), onePage: false, Cancellation);
        yield return ("query", query.Status, query.ReasonCode, query.Heap?.LiveObjects);
        RetainedReport retained = measurements.Retained(new RetainedOptions(), Cancellation);
        yield return ("retained", retained.Status, retained.ReasonCode, retained.Heap?.LiveObjects);
        WhatIfReport whatIf = measurements.WhatIf([new HeapCut(HeapCutKind.Root, retained.Roots!.Items[0].Name)], new RetainedOptions(), Cancellation);
        yield return ("whatif", whatIf.Status, whatIf.ReasonCode, whatIf.Before?.LiveObjects);
        RootPathReport roots = measurements.Roots(Cancellation).Find(address, new RootPathOptions(), Cancellation);
        yield return ("roots", roots.Status, roots.ReasonCode, null);
        ReferrerReport referrers = measurements.Roots(Cancellation).Referrers(address, new ReferrerOptions(), Cancellation);
        yield return ("referrers", referrers.Status, referrers.ReasonCode, null);
        ObjectReport retainedObject = ObjectReport.Read(session, address, new ObjectOptions { Retained = true }, Cancellation);
        yield return ("object --retained", retainedObject.Status, retainedObject.ReasonCode, null);
        ExceptionListReport exceptions = HeapExceptions.Take(session, Cancellation).Report(new ExceptionListOptions());
        yield return ("exceptions", exceptions.Status, exceptions.ReasonCode, null);
        AsyncReport calls = AsyncSnapshot.Take(session, Cancellation).Report(new AsyncOptions());
        yield return ("async", calls.Status, calls.ReasonCode, null);
    }

    /// <summary>
    /// The runtime's list of managed threads ends where one of them cannot be read. The thread that ended the process is then not
    /// said to run no managed code, and no check is decided from the threads that are left.
    /// </summary>
    [Theory]
    [MemberData(nameof(Crashes))]
    public void A_crash_on_a_lost_thread_is_not_called_native(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ClrThread thread;
        int threads;
        using (OpenDump dump = corpusCase.Open())
        {
            thread = dump.Thread(corpusCase.Facts["thread"]!["managedThreadId"]!.GetValue<int>());
            threads = dump.Runtime.Threads.Length;
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Hide(copy, [(thread.Address, thread.Address + sizeof(ulong))]));

        Finding crash = Assert.Single(report.Findings, static f => f.RuleId == "DM0013");
        Assert.StartsWith($"OS thread 0x{thread.OSThreadId:x}, which is not among the managed threads that this damaged dump still lists, ended the process with ", crash.Message.Text, StringComparison.Ordinal);
        Assert.Equal(Confidence.Medium, crash.Confidence);
        Assert.DoesNotContain(report.Rules, static r => r.Outcome is RuleOutcome.RuledOut or RuleOutcome.Failed);
        RuleRun exceptions = Assert.Single(report.Rules, static r => r.RuleId == "DM0001");
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (exceptions.Outcome, exceptions.ReasonCode));
        Assert.Matches(string.Create(CultureInfo.InvariantCulture, $"the dump is damaged: it lacks [1-{threads}] of the managed threads that the runtime counts"), exceptions.Message);
    }

    /// <summary>Without the exception, only the signal is left, which is that of an abort in native code too, so no check says which it was.</summary>
    [Theory]
    [MemberData(nameof(UnhandledExceptions))]
    public void A_crash_whose_exception_is_lost_is_no_native_crash(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong exception = Convert.ToUInt64(Assert.Single(AnalysisOf(corpusCase.DumpPath, corpusCase).Evidence.Values.OfType<ExceptionEvidence>()).Exception.Address, 16);

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Hide(copy, [Word(exception)]));

        Assert.Empty(report.Findings);
        RuleRun[] runs = [.. report.Rules.Where(static r => r.RuleId is "DM0001" or "DM0002" or "DM0013")];
        Assert.All(runs, static r => Assert.Equal((r.RuleId, RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (r.RuleId, r.Outcome, r.ReasonCode)));
        Assert.All(runs[1..], static r => Assert.Contains(", which held an exception that the dump lost, most likely the one that ended the process.", r.Message, StringComparison.Ordinal));
    }

    /// <summary>Without what an exception refers to, its cause or its stack, the rest of it is told all the same.</summary>
    [Theory]
    [MemberData(nameof(CrashesWithACause))]
    public void An_exception_is_told_without_its_cause_or_its_stack(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");
        var corpusCase = CorpusCase.Load(id);
        Assert.All(["_innerException", "_stackTrace"], part =>
        {
            AnalysisReport report = WithoutPartOfException(corpusCase, part);

            Assert.DoesNotContain(report.Rules, static r => r.Outcome == RuleOutcome.Failed);
            // The dumps that the runtime writes on Windows record no crash. Before .NET 11, which marks the exception, only its
            // stack tells there that the thread stopped where a static constructor failed.
            string rule = OperatingSystem.IsWindows() && corpusCase.RuntimeMajorVersion < 11 && part == "_stackTrace" ? "DM0001" : "DM0002";
            Assert.Contains("System.TypeInitializationException", Assert.Single(report.Findings, f => f.RuleId == rule).Message.Text, StringComparison.Ordinal);
            RuleRun crash = Assert.Single(report.Rules, static r => r.RuleId == "DM0002");
            Assert.Equal(rule == "DM0002" ? (RuleOutcome.Found, null) : (RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (crash.Outcome, crash.ReasonCode));
        });
    }

    /// <summary>Where the dump records no crash, as on Windows, only the stack of the exception tells that the thread stopped at the throw.</summary>
    [Theory]
    [MemberData(nameof(CrashesWithACause))]
    public void No_crash_is_ruled_out_without_the_stack_of_an_exception(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");
        var corpusCase = CorpusCase.Load(id);

        RuleResult result = OnDamaged(corpusCase, LosePartOfException(corpusCase, "_stackTrace"), copy =>
        {
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            return UnhandledExceptionRule.FromStacks(new RuleContext(new AnalysisState(session.Summary, session.Runtime!, Cancellation), new UnhandledExceptionRule().Descriptor), Cancellation);
        });

        // The frames of the runtime tell it on some: where an exception is dispatched, one of them is there for that alone.
        if (result.Value is not Detected)
        {
            var lost = Assert.IsType<Inconclusive>(result.Value);
            Assert.Equal(OutcomeReason.DumpDamaged, lost.Code);
            Assert.Matches("^The dump is damaged: it lacks the stack of the exception that thread [0-9]+ threw last, so whether the thread stopped at that throw is not known[.]$", lost.Reason);
        }
    }

    private static AnalysisReport WithoutPartOfException(CorpusCase corpusCase, string field) => Analyze(corpusCase, LosePartOfException(corpusCase, field));

    private static Action<string> LosePartOfException(CorpusCase corpusCase, string field)
    {
        ulong part;
        using (OpenDump dump = corpusCase.Open())
        {
            part = dump.Runtime.Heap.GetObject(Assert.Single(dump.Runtime.Threads, static t => t.CurrentException is not null).CurrentException!.Address).ReadObjectField(field).Address;
        }

        Assert.NotEqual(0UL, part);
        return copy => DumpMemory.Zero(copy, part, part + sizeof(ulong));
    }

    /// <summary>
    /// The stack of an exception tells that the runtime raised it in the call to native code that the thread is in. Without the
    /// stack, or without the runtime's record of the fields that lead to it, the abort is not said to be the native code's.
    /// </summary>
    [Theory]
    [MemberData(nameof(CrashesInACall))]
    public void An_exception_without_its_stack_is_no_native_crash(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only a Linux dump records the abort that an exception ends the process with.");
        var corpusCase = CorpusCase.Load(id);
        ulong field;
        using (OpenDump whole = corpusCase.Open())
        {
            field = DacProcess.MethodTableAt(FieldRecords.LibraryOf(whole.Runtime), whole.Runtime.Heap.ExceptionType.MethodTable)!.FirstField;
        }

        Check(WithoutPartOfException(corpusCase, "_stackTrace"));
        Check(Analyze(corpusCase, copy => DumpMemory.Hide(copy, [Word(field)])));

        void Check(AnalysisReport report)
        {
            Assert.DoesNotContain(report.Findings, static f => f.RuleId == "DM0013");
            Finding unhandled = Assert.Single(report.Findings, static f => f.RuleId == "DM0002");
            Assert.Contains("System.DllNotFoundException", unhandled.Message.Text, StringComparison.Ordinal);

            // Since .NET 11 the runtime marks the exception.
            if (corpusCase.RuntimeMajorVersion < 11)
            {
                Assert.Equal(Confidence.Medium, unhandled.Confidence);
                Assert.StartsWith("The dump is damaged: it lacks the stack of the exception", unhandled.Doubt, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>Without the stack of an exception, or its cause, nothing leads to what was null, which does not mean that nothing was.</summary>
    [Theory]
    [MemberData(nameof(CrashesForAValue))]
    public void No_value_is_ruled_out_when_a_part_of_its_exception_is_lost(string id, string part)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");

        AnalysisReport report = WithoutPartOfException(CorpusCase.Load(id), part);

        Assert.All(["DM0015", "DM0016"], rule =>
        {
            RuleRun run = Assert.Single(report.Rules, r => r.RuleId == rule);
            Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (run.Outcome, run.ReasonCode));
            Assert.StartsWith("The dump is damaged: it lacks the stack or the cause of the exception that thread ", run.Message, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// A thread that raised an exception and lost the methods between that and the program looks like one that calls native
    /// code. The exception still says that no method caught it.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnhandledExceptions))]
    public void An_exception_ended_the_process_when_the_methods_that_raise_it_are_lost(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        string crashed;
        (ulong Start, ulong End)[] methods;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrThread thread = Assert.Single(dump.Runtime.Threads, static t => t.CurrentException is not null);
            crashed = $"Thread {thread.ManagedThreadId} ended the process with an unhandled System.InvalidCastException";
            methods =
            [
                .. thread.EnumerateStackTrace().Where(static f => f.Kind == ClrStackFrameKind.ManagedMethod).Select(static f => f.Method).OfType<ClrMethod>()
                    .TakeWhile(static m => m.Name != "Limit").Select(static m => m.MethodDesc).Distinct().Order().Select(Word),
            ];
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Hide(copy, methods));

        Assert.StartsWith(crashed, Assert.Single(report.Findings, static f => f.RuleId == "DM0002").Message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(report.Findings, static f => f.RuleId == "DM0013");
    }

    /// <summary>
    /// A thread whose stack is lost looks like one that runs no managed code, waits for nothing and holds nothing. No check
    /// decides from that, a leak of objects that such a stack can hold is not surely one, and the runtime's library, which
    /// crashes on a stack of zeros, does not get to walk it.
    /// </summary>
    [Theory]
    [MemberData(nameof(WhatStacksTell))]
    public void Nothing_is_sure_from_threads_whose_stacks_are_lost(string id, bool zeros)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");
        Assert.SkipUnless(zeros || OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        (ulong Start, ulong End)[] stacks;
        using (OpenDump dump = corpusCase.Open())
        {
            stacks = [.. StacksOf(dump.Runtime)];
        }

        OnDamaged(corpusCase, Damage, copy =>
        {
            AnalysisReport report = AnalysisOf(copy, corpusCase);
            Assert.Equal(AnalysisStatus.Partial, report.Status);
            Assert.All(report.Findings, static f =>
            {
                Assert.True(f.RuleId is "DM0010" or "DM0100", f.RuleId);
                Assert.Equal(Confidence.Low, f.Confidence);
                Assert.Matches("The dump lacks the stacks of [0-9]+ threads, so the references on them are not counted[.]$", f.Doubt);
            });
            Assert.All(
                report.Rules.Where(static r => r.ReasonCode != OutcomeReason.RuntimeNotSupported && r.Outcome != RuleOutcome.Found),
                static r => Assert.Equal((r.RuleId, RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (r.RuleId, r.Outcome, r.ReasonCode)));

            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            ClrThread[] threads = [.. session.Runtime!.Threads.Where(ThreadWalk.IsLost)];
            Assert.NotEmpty(threads);
            Assert.All(threads, thread =>
            {
                StackReport stack = StackReport.Read(session, thread.ManagedThreadId, new StackOptions(), Cancellation);
                Assert.Equal(StackRootsNote.StackNotInDump, stack.RootsNote);
                Assert.All(stack.Frames!.Items, static f => Assert.Equal((FrameKind.Native, 0), (f.Kind, f.Index)));
            });
            TypeReport types = TypeReport.Read(session, new TypeOptions(), Cancellation);
            Assert.Equal((AnalysisStatus.Partial, OutcomeReason.DumpDamaged), (types.Status, types.ReasonCode));
            return true;
        });

        void Damage(string copy)
        {
            if (!zeros)
            {
                DumpMemory.Hide(copy, stacks);
                return;
            }

            foreach ((ulong start, ulong end) in stacks)
            {
                DumpMemory.Zero(copy, start, end);
            }
        }
    }

    // From the page of each stack pointer up to where the stack starts: as Windows records it, or where x64 Linux keeps the
    // thread's own data. The main thread's stack has no such end, and what lies above it is no memory of the runtime.
    private static IEnumerable<(ulong Start, ulong End)> StacksOf(ClrRuntime runtime)
    {
        const ulong MostUsed = 16 * PageSize;
        IDataReader reader = runtime.DataTarget.DataReader;
        foreach (ClrThread thread in runtime.Threads.Where(static t => t.IsAlive))
        {
            if (ThreadRegisters.Pointers(reader, thread.OSThreadId, new byte[ThreadRegisters.ContextSize]) is not var (_, stackPointer))
            {
                continue;
            }

            ulong start = PagesOf(stackPointer, stackPointer).Start;
            ulong last = thread.StackBase > stackPointer ? thread.StackBase : HeapGraph.FindThreadControlBlock(reader, stackPointer);
            last = last == 0 ? start + MostUsed : PagesOf(last, last).End;
            ulong end = start;
            while (end < last && reader.Read(end, new byte[PageSize]) == (int)PageSize)
            {
                end += PageSize;
            }

            if (end > start)
            {
                yield return (start, end);
            }
        }
    }

    /// <summary>
    /// The runtime's record of a type is small, and so is each of the 20,000 objects that leak, which lie between others. Without
    /// the record none of them can be read, nor what only they hold.
    /// </summary>
    [Theory]
    [MemberData(nameof(Leaks))]
    public void No_leak_is_ruled_out_when_the_type_of_what_leaks_is_lost(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong type = LeakedObject(corpusCase).Type;

        (AnalysisReport report, TypeReport types) = OnDamaged(corpusCase, copy => DumpMemory.Hide(copy, [(type, type + sizeof(ulong))]), copy =>
        {
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            using var measurements = new HeapMeasurements(session);
            return (AnalysisOf(copy, corpusCase), measurements.Types(new TypeOptions(), Cancellation));
        });

        Assert.Equal((AnalysisStatus.Partial, OutcomeReason.DumpDamaged), (types.Status, types.ReasonCode));
        Assert.Empty(report.Findings);
        Assert.All(
            report.Rules.Where(static r => r.RuleId is "DM0100" or "DM0101" or "DM0102"),
            static r => Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (r.Outcome, r.ReasonCode)));
    }

    /// <summary>
    /// The runtime's library goes through the types of a module in one call, which ends at the first one that the dump lacks. The
    /// type of the thread pool is behind it, and without that the pool's queues looked empty.
    /// </summary>
    [Theory]
    [MemberData(nameof(BusyPools))]
    public void Types_behind_a_lost_one_are_found(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        SkipUnlessStarved(corpusCase);
        ulong[] types;
        using (OpenDump whole = corpusCase.Open())
        {
            types = [.. whole.Runtime.BaseClassLibrary.EnumerateTypeDefToMethodTableMap().Select(static t => t.MethodTable)];
        }

        (AnalysisReport report, ulong[] found) = OnDamaged(corpusCase, copy => DumpMemory.Hide(copy, [Word(types[0])]), copy =>
        {
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            ClrModule library = session.Runtime!.CoreLibrary!;
            Assert.True(FieldRecords.LacksTypes(library));
            return (AnalysisOf(copy, corpusCase), library.EnumerateTypeDefToMethodTableMap().Select(static t => t.MethodTable).ToArray());
        });

        Assert.Equal(types.Skip(1), found);
        Assert.Single(report.Findings, static f => f.RuleId == "DM0007");
    }

    // The pool goes on adding threads while the dump is written, and one that has not taken a work item yet is idle. With many
    // processors it can have a thread for each item.
    private static void SkipUnlessStarved(CorpusCase corpusCase)
    {
        RuleRun starvation = Assert.Single(AnalysisOf(corpusCase.DumpPath, corpusCase).Rules, static r => r.RuleId == "DM0007");
        Assert.SkipUnless(starvation.Outcome == RuleOutcome.Found, $"The pool of {corpusCase.Id} does not starve. {starvation.Message}");
    }

    /// <summary>The same where the lost type is the one that leads to the queues: whether work waits is not known then.</summary>
    [Theory]
    [MemberData(nameof(BusyPools))]
    public void Queues_that_a_lost_type_leads_to_are_not_empty(string id) => WithoutType(id, "System.Threading.ThreadPool", (runtime, report, _) =>
    {
        Assert.Equal((0, true), WorkQueues.Read(runtime, Cancellation) is { } queues ? (queues.Count, queues.LacksItems) : default);
        var starvation = Assert.Single(report.Rules, static r => r.RuleId == "DM0007");
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (starvation.Outcome, starvation.ReasonCode));
    });

    [Theory]
    [MemberData(nameof(RunningTimers))]
    public void Timers_that_a_lost_type_leads_to_are_not_gone(string id) => WithoutType(id, "System.Threading.TimerQueue", (runtime, report, _) =>
    {
        Assert.Equal((0, false), ClrTimers.Read(runtime, Cancellation) is { } timers ? (timers.Count, timers.Complete) : default);
        Assert.Empty(report.Findings);
        var leak = Assert.Single(report.Rules, static r => r.RuleId == "DM0105");
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (leak.Outcome, leak.ReasonCode));
    });

    /// <summary>What the pool counts and what it logged of its number of threads only add to what the queues and the stacks show.</summary>
    [Theory]
    [MemberData(nameof(BusyPools))]
    public void A_starved_pool_is_found_without_its_counters(string id)
    {
        foreach (string type in (string[])["System.Threading.PortableThreadPool+ThreadCounts", "System.Threading.PortableThreadPool+HillClimbing"])
        {
            WithoutType(id, type, static (_, report, _) => Assert.Single(report.Findings, static f => f.RuleId == "DM0007"));
        }
    }

    /// <summary>A list of timers that leads back to one of them hides those behind it, so what is left of it rules no leak out.</summary>
    [Theory]
    [MemberData(nameof(RunningTimers))]
    public void No_timer_leak_is_ruled_out_when_a_list_of_timers_is_cut(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");
        var corpusCase = CorpusCase.Load(id);
        List<(ulong Next, ulong Timer)> links = [];
        using (OpenDump dump = corpusCase.Open())
        {
            foreach (ActiveTimer timer in ClrTimers.Read(dump.Runtime, Cancellation)!.Timers)
            {
                links.Add((timer.Timer.Type!.GetFieldByName("_next")!.GetAddress(timer.Timer.Address), timer.Timer.Address));
            }
        }

        AnalysisReport report = Analyze(corpusCase, copy => links.ForEach(l => DumpMemory.Write(copy, l.Next, l.Timer)));

        RuleRun leak = Assert.Single(report.Rules, static r => r.RuleId == "DM0105");
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (leak.Outcome, leak.ReasonCode));
        Assert.EndsWith("Some lists of timers could not be read to their end, so there can be more.", leak.Message, StringComparison.Ordinal);
    }

    /// <summary>A key that reads as zeros has a hash code of zero, as all others that were lost with it.</summary>
    [Theory]
    [MemberData(nameof(LargeTables))]
    public void Lost_keys_do_not_share_a_hash_code(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong start, length;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrObject entries = dump.Runtime.Heap.EnumerateObjects().Where(static o => o.Type is { IsArray: true, ComponentType.Name: { } name } && name.Contains("+Entry", StringComparison.Ordinal)).MaxBy(static o => o.Size);
            (start, length) = (entries.Address, entries.Size);
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Zero(copy, start + (length / 32 * 8), start + (length / 16 * 8)));

        RuleRun collisions = Assert.Single(report.Rules, static r => r.RuleId == "DM0109");
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (collisions.Outcome, collisions.ReasonCode));
        Assert.EndsWith("because the dump is damaged: some of the keys read as zeros.", collisions.Message, StringComparison.Ordinal);
    }

    /// <summary>The runtime's list of threads ends at one that the dump lost. Those that are left are too few for a finding, those that there were are not.</summary>
    [Theory]
    [MemberData(nameof(ManyThreads))]
    public void Many_threads_are_found_when_some_of_them_are_lost(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong last;
        using (OpenDump dump = corpusCase.Open())
        {
            last = dump.Runtime.Threads[^30].Address;
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Hide(copy, [Word(last)]));

        Finding threads = Assert.Single(report.Findings, static f => f.RuleId == "DM0008");
        Assert.InRange(int.Parse(threads.Message.Text.Split(' ')[0], CultureInfo.InvariantCulture), ExcessiveThreadsRule.MinThreads / 2, ExcessiveThreadsRule.MinThreads - 1);
        Assert.Equal(Confidence.Low, threads.Confidence);
        Assert.Matches("^The dump is damaged: it lacks [0-9]+ of the managed threads that the runtime counts. The finding counts them as threads that run this method too. ", threads.Doubt);
    }

    /// <summary>What a library's threads work for shows that nothing can end them, so their number alone rules nothing out where some of that is lost.</summary>
    [Theory]
    [MemberData(nameof(DroppedThreads))]
    public void Threads_of_a_library_are_not_few_when_what_they_work_for_is_lost(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");
        var corpusCase = CorpusCase.Load(id);
        (ulong Start, ulong End)[] schedulers;
        using (OpenDump dump = corpusCase.Open())
        {
            schedulers = [.. dump.Objects("System.Reactive.Concurrency.EventLoopScheduler").Select(static o => PagesOf(o.Address, o.Address + o.Size))];
        }

        AnalysisReport report = Analyze(corpusCase, copy => Array.ForEach(schedulers[10..], s => DumpMemory.Zero(copy, s.Start, s.End)));

        RuleRun threads = Assert.Single(report.Rules, static r => r.RuleId == "DM0008");
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (threads.Outcome, threads.ReasonCode));
    }

    /// <summary>One lost queue hides neither the work that waits in the others nor that a part of it is lost.</summary>
    [Theory]
    [MemberData(nameof(BusyPools))]
    public void A_starved_pool_is_found_when_one_of_its_queues_is_lost(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");
        var corpusCase = CorpusCase.Load(id);
        SkipUnlessStarved(corpusCase);
        WorkQueue lost;
        long left;
        (ulong Start, ulong End) memory;
        using (OpenDump whole = corpusCase.Open())
        {
            WorkQueues queues = WorkQueues.Read(whole.Runtime, Cancellation)!;
            Assert.False(queues.LacksItems);
            lost = queues.Queues.Where(static q => q.Kind == WorkQueueKind.Local).MinBy(static q => q.Count)!;
            left = queues.Count - lost.Count;
            memory = (lost.Queue.Address, lost.Queue.Address + lost.Queue.Size);
        }

        (AnalysisReport report, ThreadPoolReport pool) = OnDamaged(corpusCase, copy => DumpMemory.Zero(copy, memory.Start, memory.End), copy =>
        {
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            return (AnalysisOf(copy, corpusCase), ThreadPoolSnapshot.Take(session, Cancellation).Report(new ThreadPoolOptions()));
        });

        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"its queues hold at least {left:N0} work item"), Assert.Single(report.Findings, static f => f.RuleId == "DM0007").Message.Text, StringComparison.Ordinal);
        Assert.Equal((AnalysisStatus.Partial, OutcomeReason.DumpDamaged, left), (pool.Status, pool.ReasonCode, pool.QueuedWorkItems));
        Assert.Contains(pool.Notes, static n => n.StartsWith("The dump is damaged: ", StringComparison.Ordinal));
    }

    /// <summary>Up to .NET 8 an array on the heap holds the static fields, so without it the pool looks like one that never had work.</summary>
    [Theory]
    [MemberData(nameof(BusyPools))]
    public void No_starvation_is_ruled_out_when_the_field_of_the_queues_is_lost(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Memory is changed in a Linux or a Windows dump only.");
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.RuntimeMajorVersion < 9, "The static fields are not on the heap.");
        (ulong Start, ulong End) page;
        using (OpenDump whole = corpusCase.Open())
        {
            ulong field = whole.Runtime.BaseClassLibrary.GetTypeByName("System.Threading.ThreadPool")!.GetStaticFieldByName("s_workQueue")!.GetAddress(Assert.Single(whole.Runtime.AppDomains));
            page = PagesOf(field, field + sizeof(ulong));
        }

        RuleRun pool = Assert.Single(Analyze(corpusCase, copy => DumpMemory.Zero(copy, page.Start, page.End)).Rules, static r => r.RuleId == "DM0007");

        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (pool.Outcome, pool.ReasonCode));
    }

    /// <summary>
    /// ClrMD takes every struct for a class where the dump lost what the runtime keeps of System.ValueType, and an array of structs
    /// for one of references. Without the method table of that type as well, no struct is known, nor an array of them.
    /// </summary>
    [Theory]
    [MemberData(nameof(KeptArrays))]
    public void Structs_of_an_array_are_read_without_the_base_type_of_all_structs(string id)
    {
        string[] whole = Findings(AnalysisOf(CorpusCase.Load(id).DumpPath, CorpusCase.Load(id)));

        WithoutType(id, "System.ValueType", (_, report, hasTable) =>
        {
            Assert.True(hasTable ? whole.SequenceEqual(Findings(report)) : report.Findings.All(static f => f is { Confidence: not Confidence.High, Doubt: { } doubt } && doubt.Contains("The dump is damaged: in ", StringComparison.Ordinal)), string.Join('\n', Findings(report)));
            Assert.All(report.Rules, static r => Assert.Contains(r.Outcome, (RuleOutcome[])[RuleOutcome.Found, RuleOutcome.Inconclusive]));
        });

        static string[] Findings(AnalysisReport report) => [.. report.Findings.Select(static f => $"{f.RuleId}: {f.Message.Text}")];
    }

    // Without the record of a type that its method table refers to, the library lists the type, and says nothing else of it.
    private static void WithoutType(string id, string name, Action<ClrRuntime, AnalysisReport, bool> check)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong type, ofClass;
        using (OpenDump whole = corpusCase.Open())
        {
            type = whole.Runtime.BaseClassLibrary.GetTypeByName(name)!.MethodTable;
            ofClass = DacProcess.MethodTableAt(FieldRecords.LibraryOf(whole.Runtime), type)!.Class;
        }

        foreach (ulong lost in (ulong[])[type, ofClass])
        {
            OnDamaged(corpusCase, copy => DumpMemory.Hide(copy, [Word(lost)]), copy =>
            {
                using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
                Assert.True(FieldRecords.LacksTypes(session.Runtime!.CoreLibrary!));
                check(session.Runtime!, AnalysisOf(copy, corpusCase), lost != type);
                return true;
            });
        }
    }

    /// <summary>One record of the garbage collector leads to the next, so without one most of the heap can be missing.</summary>
    [Theory]
    [MemberData(nameof(KeptArrays))]
    public void A_heap_is_not_small_when_the_record_of_a_part_of_it_is_lost(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong segment;
        using (OpenDump whole = corpusCase.Open())
        {
            Assert.False(DacProcess.LacksSegments(whole.Runtime.Heap));
            segment = whole.Runtime.Heap.Segments.MaxBy(static s => s.Length)!.Address;
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Hide(copy, [Word(segment)]));

        AssertNoHeapCheckIsSure(report, "it lacks the runtime's record of a part of its heap, so a heap walk misses the objects in it.");
    }

    /// <summary>ClrMD leaves out a heap of the server garbage collector whose record it cannot read.</summary>
    [Theory]
    [MemberData(nameof(ServerHeaps))]
    public void A_heap_is_not_small_when_one_of_its_heaps_is_lost(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong lost;
        int segments;
        using (OpenDump whole = corpusCase.Open())
        {
            Assert.False(DacProcess.LacksSegments(whole.Runtime.Heap));
            lost = whole.Runtime.Heap.SubHeaps[^1].Address;
            segments = whole.Runtime.Heap.Segments.Length;
        }

        (AnalysisReport report, SegmentReport heap) = OnDamaged(corpusCase, copy => DumpMemory.Hide(copy, [(lost, lost + PageSize)]), copy =>
        {
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            return (AnalysisOf(copy, corpusCase), SegmentReport.Read(session));
        });

        Assert.Equal((AnalysisStatus.Partial, OutcomeReason.DumpDamaged), (heap.Status, heap.ReasonCode));
        Assert.InRange(heap.Segments.Total, 1, segments - 1);
        AssertNoHeapCheckIsSure(report, "it lacks the runtime's record of a part of its heap, so a heap walk misses the objects in it.");
    }

    /// <summary>The library lists the GC handles up to the first part of their table that it cannot read, which can be none.</summary>
    [Theory]
    [MemberData(nameof(Leaks))]
    public void Objects_are_not_garbage_when_the_handles_that_can_hold_them_are_lost(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong handle;
        using (OpenDump whole = corpusCase.Open())
        {
            Assert.False(DacProcess.LacksHandles(whole.Runtime));
            handle = whole.Runtime.EnumerateHandles().First().Address;
        }

        (AnalysisReport report, HandleReport handles) = OnDamaged(corpusCase, copy => DumpMemory.Hide(copy, [PagesOf(handle, handle + sizeof(ulong))]), copy =>
        {
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            return (AnalysisOf(copy, corpusCase), HandleTable.Take(session, Cancellation).Report(new HandleOptions()));
        });

        Assert.Equal((AnalysisStatus.Partial, OutcomeReason.DumpDamaged), (handles.Status, handles.ReasonCode));
        AssertNoHeapCheckIsSure(report, "it lacks some of the runtime's GC handles, so an object that only a handle holds looks like garbage.");
    }

    /// <summary>
    /// The bounds of the finalization queue tell how many objects wait for their finalizers, also where the dump lost a part of
    /// their addresses.
    /// </summary>
    [Theory]
    [MemberData(nameof(FinalizerBacklogs))]
    public void Objects_in_a_lost_part_of_the_finalization_queue_are_counted(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        MemoryRange ready;
        using (OpenDump whole = corpusCase.Open())
        {
            Assert.False(FinalizationQueues.IsLost(whole.Runtime.Heap));
            ready = whole.Runtime.Heap.SubHeaps.Select(static h => h.FinalizerQueueRoots).MaxBy(static r => r.Length);
        }

        int waiting = (int)(ready.Length / sizeof(ulong));
        (AnalysisReport report, FinalizerQueueReport queue) = OnDamaged(corpusCase, copy => DumpMemory.Hide(copy, [(ready.Start, ready.Start + (ready.Length / 2 & ~7UL))]), copy =>
        {
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            return (AnalysisOf(copy, corpusCase), FinalizerQueueReport.Read(session, new FinalizerQueueOptions(), Cancellation));
        });

        Assert.Equal((AnalysisStatus.Partial, OutcomeReason.DumpDamaged), (queue.Status, queue.ReasonCode));
        Finding backlog = Assert.Single(report.Findings, static f => f.RuleId == "DM0103");
        Assert.StartsWith(string.Create(CultureInfo.InvariantCulture, $"{waiting:N0} objects are waiting for the finalizer thread; "), backlog.Message.Text, StringComparison.Ordinal);
        AssertNoHeapCheckIsSure(report, "it lacks a part of the runtime's finalization queue, so an object that waits there for its finalizer looks like garbage.");
    }

    /// <summary>A module whose types, or whose methods on a stack, a check looks for by their names.</summary>
    public static TheoryData<string, string> ModulesLookedInto
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach ((string scenario, string module) in new[] { ("timer-leak", "System.Private.CoreLib.dll"), ("blocked-finalizer", "DumpMiner.Corpus.dll"), ("dedicated-workers", "DumpMiner.Corpus.dll") })
            {
                foreach (string id in CorpusCase.IdsOf(scenario))
                {
                    data.Add(id, module);
                }
            }

            return data;
        }
    }

    /// <summary>A module's record leads to that of its file, without which its types and methods are listed and have no names.</summary>
    [Theory]
    [MemberData(nameof(ModulesLookedInto))]
    public void Nothing_is_ruled_out_when_a_module_lost_the_names_of_its_types(string id, string name)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong lost;
        using (OpenDump whole = corpusCase.Open())
        {
            Assert.Equal(0, FieldRecords.LostModules(whole.Runtime));
            IDataReader memory = whole.Runtime.DataTarget.DataReader;
            ulong module = whole.Runtime.EnumerateModules().First(m => Path.GetFileName(m.Name) == name).Address;
            lost = Enumerable.Range(0, 64)
                .Select(i => memory.ReadPointer(module + ((ulong)i * sizeof(ulong))))
                .Where(p => p % sizeof(ulong) == 0 && p - module >= PageSize && memory.ReadPointer(p, out _))
                .Distinct()
                .First(p =>
                {
                    using OpenDump without = corpusCase.Open(new MemoryWithout(memory, [new MemoryRange(p, p + sizeof(ulong))]));
                    return FieldRecords.LostModules(without.Runtime) == 1;
                });
        }

        (AnalysisReport report, TimerReport timers) = OnDamaged(corpusCase, copy => DumpMemory.Hide(copy, [Word(lost)]), copy =>
        {
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            return (AnalysisOf(copy, corpusCase), TimerReport.Read(session, new TimerOptions(), Cancellation));
        });

        Assert.Equal(AnalysisStatus.Partial, report.Status);
        Assert.DoesNotContain(report.Rules, static r => r.Outcome == RuleOutcome.RuledOut);
        Assert.DoesNotContain(report.Findings, static f => f.RuleId == "DM0008"); // Threads whose methods have no names are not all in one method.
        Assert.Contains(report.Rules, static r => (r.Outcome, r.ReasonCode) == (RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged)
            && r.Message!.EndsWith("because the dump is damaged: it lacks the runtime's record of 1 of its modules, so types and methods that checks look for by name have none.", StringComparison.Ordinal));
        Assert.Equal(name == "System.Private.CoreLib.dll", timers.Status == AnalysisStatus.Partial);
    }

    /// <summary>
    /// The runtime lists the memory of its types and stubs block by block. ClrMD leaves out all of a kind when a block is lost,
    /// and with the stubs go the methods that delegates call.
    /// </summary>
    [Theory]
    [MemberData(nameof(RunningTimers))]
    public void Nothing_is_ruled_out_when_the_lists_of_types_and_stubs_are_lost(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        (ulong, ulong)[] lost;
        using (OpenDump whole = corpusCase.Open())
        {
            // A loader allocator holds the heaps, each of which leads to its first block: the next one, where it starts, and its size.
            Assert.False(DacProcess.LacksLoaderHeaps(whole.Runtime));
            IDataReader memory = whole.Runtime.DataTarget.DataReader;
            ClrModule library = whole.Runtime.CoreLibrary!;
            HashSet<(ulong, ulong)> heaps = [.. library.EnumerateLoaderAllocatorHeaps().Select(static h => (h.MemoryRange.Start, h.MemoryRange.Length))];
            lost =
            [
                .. Enumerable.Range(0, 1024)
                    .Select(i => memory.ReadPointer(library.LoaderAllocator + ((ulong)i * sizeof(ulong))))
                    .Where(p => heaps.Contains((memory.ReadPointer(p + sizeof(ulong)), memory.ReadPointer(p + (2 * sizeof(ulong))))))
                    .Distinct()
                    .Order()
                    .Select(Word),
            ];
        }

        Assert.NotEmpty(lost);
        (AnalysisReport report, RuntimeReport runtime) = OnDamaged(corpusCase, copy => DumpMemory.Hide(copy, lost), copy =>
        {
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            return (AnalysisOf(copy, corpusCase), RuntimeReport.ReadDomains(session, Cancellation));
        });

        Assert.Equal((AnalysisStatus.Partial, OutcomeReason.DumpDamaged), (runtime.Status, runtime.ReasonCode));
        Assert.Equal(AnalysisStatus.Partial, report.Status);
        Assert.DoesNotContain(report.Rules, static r => r.Outcome == RuleOutcome.RuledOut);
        Assert.Contains(report.Rules, static r => (r.Outcome, r.ReasonCode) == (RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged)
            && r.Message!.EndsWith("because the dump is damaged: it lacks a part of the runtime's lists of its types and stubs, so some of the methods that delegates call cannot be found.", StringComparison.Ordinal));
    }

    private static void AssertNoHeapCheckIsSure(AnalysisReport report, string why)
    {
        Assert.Equal(AnalysisStatus.Partial, report.Status);
        Assert.All(report.Rules.Where(static r => r.RuleId is "DM0100" or "DM0101" or "DM0102"), rule =>
        {
            if (rule.Outcome == RuleOutcome.Found)
            {
                return;
            }

            Assert.Equal((rule.RuleId, RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (rule.RuleId, rule.Outcome, rule.ReasonCode));
            Assert.EndsWith($"he dump is damaged: {why}", rule.Message, StringComparison.Ordinal);
        });
        Assert.All(report.Findings.Where(static f => f.RuleId is "DM0100" or "DM0101" or "DM0102"), finding =>
        {
            Assert.NotEqual(Confidence.High, finding.Confidence);
            Assert.EndsWith($"he dump is damaged: {why} What was lost, such as another reference, can change this finding.", finding.Doubt, StringComparison.Ordinal);
        });
    }

    /// <summary>An object that the process itself overwrote is no part that the file lost: the rest of the heap can be read.</summary>
    [Theory]
    [MemberData(nameof(Leaks))]
    public void An_object_that_the_process_overwrote_is_no_damage_of_the_dump(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong address = LeakedObject(corpusCase).Address;

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Write(copy, address, 0x0041_0041_0041_0041));

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        Assert.Single(report.Findings, static f => f.RuleId == "DM0100");
    }

    /// <summary>
    /// A monitor is known by the address of its object, on the stacks as in the table of who holds which one. So a deadlock is
    /// found also when the dump lost the type of the objects.
    /// </summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void A_deadlock_on_objects_whose_type_is_lost_is_found(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong type;
        using (OpenDump dump = corpusCase.Open())
        {
            type = dump.Runtime.Heap.EnumerateObjects().First(static o => o.Type?.Name?.EndsWith(".Account", StringComparison.Ordinal) == true).Type!.MethodTable;
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Hide(copy, [(type, type + sizeof(ulong))]));

        Finding deadlock = Assert.Single(report.Findings, static f => f.RuleId == "DM0003");
        Assert.Matches("^Threads [0-9]+ and [0-9]+ wait for each other's locks on an object whose type the dump lacks in a cycle", deadlock.Message.Text);
        Assert.DoesNotContain(deadlock.Subjects, static s => s.Kind == SubjectKind.Type);
    }

    /// <summary>A thread that waits for a lock which the dump lost looks like one that waits for none.</summary>
    [Theory]
    [MemberData(nameof(WriterLocks))]
    public void A_lost_lock_is_not_one_that_no_thread_waits_for(string id) =>
        AssertNotRuledOut(id, "DM0004", static dump => dump.Objects("System.Threading.ReaderWriterLockSlim"));

    /// <summary>The tasks that the owner of a lock waits for show who needs the lock. Without them nothing closes the circle.</summary>
    [Theory]
    [MemberData(nameof(LocksAcrossTasks))]
    public void No_deadlock_is_ruled_out_when_the_tasks_in_it_are_lost(string id) =>
        AssertNotRuledOut(id, "DM0003", static dump => dump.Objects("System.Threading.Tasks.Task"));

    private static void AssertNotRuledOut(string id, string rule, Func<OpenDump, IEnumerable<ClrObject>> objects)
    {
        // What a frame of a dump on Windows refers to is not always known.
        Assert.SkipUnless(OperatingSystem.IsLinux(), "On Windows, no dump shows that a lock is lost.");
        var corpusCase = CorpusCase.Load(id);
        (ulong Start, ulong End)[] lost;
        using (OpenDump dump = corpusCase.Open())
        {
            lost = [.. objects(dump).Select(static o => PagesOf(o.Address, o.Address + o.Size)).Distinct()];
        }

        RuleRun run = Assert.Single(Analyze(corpusCase, copy => Array.ForEach(lost, p => DumpMemory.Zero(copy, p.Start, p.End))).Rules, r => r.RuleId == rule);
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (run.Outcome, run.ReasonCode));
    }

    /// <summary>
    /// A thread of which the dump lacks the method that it runs looks like one that waits for nothing. That does not rule a
    /// deadlock out.
    /// </summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void No_deadlock_is_ruled_out_when_the_methods_that_wait_are_lost(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        (ulong Start, ulong End)[] methods;
        using (OpenDump dump = corpusCase.Open())
        {
            methods =
            [
                .. new ThreadStacks(dump.Runtime, dac: null, Cancellation).Activities.Where(static a => a.Blocking == Blocking.Lock)
                    .SelectMany(static a => a.Frames.Take(a.CallerIndex)).Select(static f => f.Method?.MethodDesc).OfType<ulong>().Distinct().Order()
                    .Select(static m => (m, m + sizeof(ulong))),
            ];
        }

        (AnalysisReport report, LockReport locks) = OnDamaged(corpusCase, copy => DumpMemory.Hide(copy, methods), copy =>
        {
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            return (AnalysisOf(copy, corpusCase), LockReport.Read(session, Cancellation));
        });

        Assert.Equal((AnalysisStatus.Partial, OutcomeReason.DumpDamaged), (locks.Status, locks.ReasonCode));
        RuleRun deadlock = Assert.Single(report.Rules, static r => r.RuleId == "DM0003");
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (deadlock.Outcome, deadlock.ReasonCode));
        Assert.Matches("because the dump is damaged: some or all of the methods that [2-5] threads run cannot be found[.]$", deadlock.Message);
        Assert.DoesNotContain(report.Rules, static r => r.Outcome == RuleOutcome.RuledOut);
    }

    /// <summary>
    /// A thread holds the lock that async calls wait for, and the dump lost the method that shows it. The calls then look as if
    /// nothing can end their wait, which the finding takes back.
    /// </summary>
    [Theory]
    [MemberData(nameof(HeldLocks))]
    public void A_wait_for_what_a_lost_method_holds_is_not_surely_endless(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong flush;
        using (OpenDump dump = corpusCase.Open())
        {
            flush = Assert.Single(dump.Runtime.Threads.SelectMany(static t => t.EnumerateStackTrace()).Select(static f => f.Method).OfType<ClrMethod>(), static m => m.Name == "Flush").MethodDesc;
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Hide(copy, [Word(flush)]));

        Finding hang = Assert.Single(report.Findings, static f => f.RuleId == "DM0010");
        Assert.Contains("JournalWriter.AppendAsync may wait forever", hang.Message.Text, StringComparison.Ordinal);
        Assert.Equal(Confidence.Low, hang.Confidence);
        Assert.EndsWith(
            " The dump is damaged: some or all of the methods that 1 thread runs cannot be found. What was lost, such as another reference, can change this finding.",
            hang.Doubt,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The library tells nothing of the runtime's threads where it cannot read the first of them or the finalizer thread. Such a
    /// dump lists no thread, which does not mean that none waits for a lock.
    /// </summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void No_deadlock_is_ruled_out_when_the_list_of_threads_is_lost(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong first;
        ulong finalizer;
        using (OpenDump dump = corpusCase.Open())
        {
            first = dump.Runtime.Threads[0].Address;
            finalizer = dump.Runtime.Threads.Single(static t => t.IsFinalizer).Address;
        }

        Assert.All(new[] { first, finalizer }, thread =>
        {
            (AnalysisReport report, ThreadReport threads) = OnDamaged(corpusCase, copy => DumpMemory.Hide(copy, [Word(thread)]), copy =>
            {
                using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
                return (AnalysisOf(copy, corpusCase), ThreadReport.Read(session, Cancellation));
            });

            Assert.Equal((AnalysisStatus.Partial, OutcomeReason.DumpDamaged), (threads.Status, threads.ReasonCode));
            RuleRun deadlock = Assert.Single(report.Rules, static r => r.RuleId == "DM0003");
            Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (deadlock.Outcome, deadlock.ReasonCode));
            Assert.EndsWith("because the dump is damaged: it lacks the runtime's list of its managed threads.", deadlock.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(report.Rules, static r => r.Outcome is RuleOutcome.RuledOut or RuleOutcome.NotApplicable);
        });
    }

    /// <summary>
    /// Up to .NET 10 the sync block of an object tells who holds its monitor. One that the dump lost leaves a deadlock open when it
    /// is part of it, and costs nothing else: the others are read, and the objects they belong to are not corrupted.
    /// </summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void A_lost_sync_block_costs_only_its_own_monitor(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        IReadOnlyList<DacSyncBlock> blocks;
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation))
        {
            blocks = session.Dac!.SyncBlocks()!.Entries;
        }

        Assert.All(blocks, block =>
        {
            (AnalysisReport report, SyncBlockReport table, HeapVerificationReport heap) = OnDamaged(corpusCase, copy => DumpMemory.Hide(copy, [Word(block.Address)]), copy =>
            {
                using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
                return (AnalysisOf(copy, corpusCase), SyncBlockReport.Read(session, new SyncBlockOptions()), HeapVerificationReport.Read(session, new HeapVerificationOptions(), Cancellation));
            });

            Assert.Equal((AnalysisStatus.Partial, OutcomeReason.DumpDamaged), (table.Status, table.ReasonCode));
            Assert.Equal(blocks.Where(b => b != block).Select(static b => (int)b.Index), table.Entries!.Items.Select(static e => e.Index));
            Assert.Empty(heap.Corruptions!.Items);
            RuleRun deadlock = Assert.Single(report.Rules, static r => r.RuleId == "DM0003");
            Assert.Equal(corpusCase.RuntimeMajorVersion >= 11 || block.MonitorHeld == 0 ? (RuleOutcome.Found, null) : (RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (deadlock.Outcome, deadlock.ReasonCode));
        });
    }

    /// <summary>
    /// The runtime reports what the code that waits for a lock works with, the lock first of all. When it reports nothing, and the
    /// walk ends before the code that called, a damaged dump lost what the walk needs, and with it the lock.
    /// </summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void A_lock_is_lost_when_nothing_on_the_stack_refers_to_it(string id)
    {
        using OpenDump dump = CorpusCase.Load(id).Open();
        IReadOnlyList<ThreadActivity> activities = new ThreadStacks(dump.Runtime, dac: null, Cancellation).Activities;

        var whole = new LockTable(dump.Runtime, dac: null, activities, Cancellation);
        var cut = new LockTable(dump.Runtime, dac: null, activities.Select(static a => a with { CallerIndex = -1 }), static _ => [], Cancellation);

        Assert.Equal((0, 0), (whole.UnknownWaiters.Count, whole.LostLocks));
        Assert.Equal((2, OperatingSystem.IsWindows() ? 0 : 2), (cut.UnknownWaiters.Count, cut.LostLocks));
    }

    /// <summary>
    /// The name of a method is in its file's metadata: when the dump lost that, the file on this machine has it, and without the
    /// file the method is shown by its token. Neither is damage: a heap dump of Windows never has the metadata.
    /// </summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void A_method_is_named_by_its_file_or_else_shown_by_its_token(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        (ulong Start, ulong End) metadata;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrModule program = dump.Runtime.EnumerateModules().Single(m => Path.GetFileName(m.Name) == corpusCase.ProgramFile);
            metadata = PagesOf(program.MetadataAddress, program.MetadataAddress + program.MetadataLength);
        }

        using var elsewhere = new DumpWithoutCode(corpusCase, withNames: false);
        string[] whole = ProgramMethods(Analyze(corpusCase, static _ => { }));
        string[] fromFile = ProgramMethods(Analyze(corpusCase, copy => DumpMemory.Hide(copy, [metadata])));
        string[] tokens = ProgramMethods(AnalysisOf(elsewhere.Path, corpusCase));

        Assert.NotEmpty(whole);
        Assert.Equal(whole, fromFile);
        Assert.Equal(whole.Length, tokens.Length);
        Assert.All(tokens, t => Assert.Matches($"^{Regex.Escape(corpusCase.ProgramFile)}!0x06[0-9a-f]{{6}}$", t));

        string[] ProgramMethods(AnalysisReport report)
        {
            Assert.DoesNotContain(report.Rules, static r => r.ReasonCode == OutcomeReason.DumpDamaged);
            Assert.Equal(RuleOutcome.Found, Assert.Single(report.Rules, static r => r.RuleId == "DM0003").Outcome);
            return [.. report.Evidence.Values.OfType<ThreadGroupEvidence>().SelectMany(static g => g.Frames).Where(f => f.Module == corpusCase.ProgramFile).Select(static f => f.Name)];
        }
    }

    /// <summary>A method is shown by its token too when the metadata in the dump is there but damaged, and every check still runs.</summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void A_method_whose_name_is_damaged_is_shown_by_its_token(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        string[] whole = Methods(static _ => { });
        ulong metadata, names;
        string token;
        using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation))
        {
            ClrMethod method = session.Runtime!.Threads.SelectMany(static t => t.EnumerateStackTrace()).Select(static f => f.Method).OfType<ClrMethod>()
                .First(m => Path.GetFileName(m.Type.Module.Name) == corpusCase.ProgramFile && whole.Contains(ClrMapping.MethodName(m)));
            token = $"{corpusCase.ProgramFile}!0x{method.MetadataToken:x8}";
            metadata = method.Type.Module.MetadataAddress;
            MetadataReader reader = new TokenLookup(session, session.Runtime).Reader(method.Type.Module)!;
            // A row starts with the address of the method's code and two sets of flags; the places of its name and its signature follow (ECMA-335, II.22.26).
            int row = (method.MetadataToken & 0xffffff) - 1;
            names = metadata + (ulong)(reader.GetTableMetadataOffset(TableIndex.MethodDef) + (row * reader.GetTableRowSize(TableIndex.MethodDef)) + 8);
        }

        Assert.DoesNotContain(token, whole);
        Assert.Contains(token, Methods(copy => DumpMemory.Write(copy, names, ulong.MaxValue)));
        // Without the length of the version that the metadata starts with, none of it can be read, and the file has the names.
        Assert.Equal(whole, Methods(copy => DumpMemory.Write(copy, metadata + 12, ulong.MaxValue)));

        string[] Methods(Action<string> damage)
        {
            AnalysisReport report = Analyze(corpusCase, damage);
            Assert.DoesNotContain(report.Rules, static r => r.Outcome == RuleOutcome.Failed);
            return [.. report.Evidence.Values.OfType<ThreadGroupEvidence>().SelectMany(static g => g.Frames).Select(static f => f.Name)];
        }
    }

    /// <summary>
    /// A rule that reads the program's code says that it does not know where the metadata of the code is damaged. Here the names of
    /// one table are, in every module of the program.
    /// </summary>
    [Theory]
    [MemberData(nameof(ReadersOfCode))]
    public void A_rule_that_reads_code_runs_to_its_end_on_damaged_names(string id, TableIndex table)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        List<(ulong Address, byte[] Rows)> damage = [];
        using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation))
        {
            var lookup = new TokenLookup(session, session.Runtime!);
            foreach (ClrModule module in session.Runtime!.EnumerateModules().Where(static m => m.MetadataAddress != 0 && CodeReader.IsOfProgram(m)))
            {
                MetadataReader reader = lookup.Reader(module)!;
                if (reader.GetTableRowCount(table) == 0)
                {
                    continue;
                }

                int size = reader.GetTableRowSize(table), name = PlaceOfName(reader, table);
                ulong start = module.MetadataAddress + (ulong)reader.GetTableMetadataOffset(table);
                byte[] rows = new byte[size * reader.GetTableRowCount(table)];
                Assert.Equal(rows.Length, session.Runtime.DataTarget.DataReader.Read(start, rows));
                for (int row = 0; row < rows.Length; row += size)
                {
                    rows.AsSpan(row + name, WidthOf(reader, HeapIndex.String)).Fill(byte.MaxValue);
                }

                damage.Add((start, rows));
            }
        }

        Assert.NotEmpty(damage);
        AnalysisReport report = Analyze(corpusCase, copy => damage.ForEach(d => DumpMemory.Write(copy, d.Address, d.Rows)));

        Assert.DoesNotContain(report.Rules, static r => r.Outcome == RuleOutcome.Failed);

        // ECMA-335, II.22: what a row has before its name, or behind it.
        static int PlaceOfName(MetadataReader reader, TableIndex table) => table switch
        {
            TableIndex.TypeDef => 4,
            TableIndex.Field => 2,
            TableIndex.MethodDef => 8,
            TableIndex.MemberRef => reader.GetTableRowSize(table) - WidthOf(reader, HeapIndex.Blob) - WidthOf(reader, HeapIndex.String),
            _ => throw new ArgumentOutOfRangeException(nameof(table)),
        };

        static int WidthOf(MetadataReader reader, HeapIndex heap) => reader.GetHeapSize(heap) > ushort.MaxValue ? sizeof(uint) : sizeof(ushort);
    }

    /// <summary>
    /// A dump opens without the page in which the runtime keeps the record of its first assembly, although no module can be listed
    /// then, and no field of a type of the runtime's library read.
    /// </summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void A_dump_without_the_record_of_an_assembly_opens(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong assembly;
        using (OpenDump dump = corpusCase.Open())
        {
            assembly = dump.Runtime.BaseClassLibrary.AssemblyAddress;
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Hide(copy, [PagesOf(assembly, assembly + sizeof(ulong))]));

        Assert.All(report.Rules, static r => Assert.Equal((r.RuleId, RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (r.RuleId, r.Outcome, r.ReasonCode)));
    }

    /// <summary>Such a dump opens too when it lacks a part of its heap, which makes it look for the object before the missing part.</summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void A_dump_without_the_record_of_an_assembly_and_a_part_of_the_heap_opens(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        (ulong Start, ulong End)[] pages;
        using (OpenDump dump = corpusCase.Open())
        {
            ulong assembly = dump.Runtime.BaseClassLibrary.AssemblyAddress;
            ClrObject array = dump.Runtime.Heap.EnumerateObjects().First(static o => o.IsArray && o.Size > 2 * PageSize);
            pages = [.. new[] { PagesOf(assembly, assembly + sizeof(ulong)), PagesOf(array.Address + PageSize, array.Address + PageSize + sizeof(ulong)) }.Order()];
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Hide(copy, pages));

        Assert.All(report.Rules, static r => Assert.Equal((r.RuleId, RuleOutcome.Inconclusive), (r.RuleId, r.Outcome)));
    }

    /// <summary>
    /// The runtime's library goes to the type that a field is declared with on its own, and ends the process where the record of that type
    /// is something else. Here this is so for types that no object has, which takes nothing from the heap.
    /// </summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void The_types_of_fields_can_have_lost_their_records(string id) =>
        AssertDeadlockIsFoundWithoutTypes(id, static (copy, type) =>
        {
            // What a .NET 8 dump had after random damage: the flags, the sizes, and the numbers of methods and interfaces.
            DumpMemory.Write(copy, type, 0xa0da8863cdaeff55);
            DumpMemory.Write(copy, type + sizeof(ulong), 0x3b715639ba919372);
        });

    /// <summary>In memory that reads as zeros, a type has no class, as the one of the heap's free space.</summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void The_types_of_fields_can_read_as_zeros(string id) =>
        AssertDeadlockIsFoundWithoutTypes(id, static (copy, type) => DumpMemory.Zero(copy, type, type + (MethodTableWords * sizeof(ulong))));

    private static void AssertDeadlockIsFoundWithoutTypes(string id, Action<string, ulong> lose)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong[] types;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrHeap heap = dump.Runtime.Heap;
            HashSet<ulong> onHeap = [.. heap.EnumerateObjects().Select(static o => o.Type!.MethodTable)];
            types = [.. dump.Runtime.BaseClassLibrary.EnumerateTypeDefToMethodTableMap().Select(t => dump.Runtime.GetTypeByMethodTable(t.MethodTable)).OfType<ClrType>()
                .SelectMany(static t => t.Fields.Select(static f => f.Type).Concat(t.StaticFields.Select(static f => f.Type))).OfType<ClrType>()
                .Where(t => t.IsValueType && !t.IsPrimitive && !onHeap.Contains(t.MethodTable) && t.Module == dump.Runtime.BaseClassLibrary).Select(static t => t.MethodTable).Distinct()];
        }

        Assert.NotEmpty(types);
        AnalysisReport report = Analyze(corpusCase, copy => Array.ForEach(types, t => lose(copy, t)));

        Assert.DoesNotContain(report.Rules, static r => r.Outcome == RuleOutcome.Failed);
        Assert.Equal(RuleOutcome.Found, Assert.Single(report.Rules, static r => r.RuleId == "DM0003").Outcome);
    }

    /// <summary>
    /// To tell whether a profiler gave a method its IL, the runtime's library goes through the methods of all types, from one group of
    /// their records to the next, and ends the process where one is something else. The other checks still run.
    /// </summary>
    /// <param name="id">The corpus case.</param>
    /// <param name="offset">Which part of the first group of each type is lost: its type, or what its first method's record starts with.</param>
    [Theory]
    [MemberData(nameof(PartsOfMethods))]
    public void Profiler_code_is_not_ruled_out_when_records_of_methods_are_lost(string id, ulong offset)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong[] groups;
        string library;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrRuntime runtime = dump.Runtime;
            library = Path.GetFileName(runtime.BaseClassLibrary.Name)!;
            HashSet<ulong> onHeap = [.. runtime.Heap.EnumerateObjects().Select(static o => o.Type!.MethodTable)];
            groups = [.. runtime.BaseClassLibrary.EnumerateTypeDefToMethodTableMap().Where(t => !onHeap.Contains(t.MethodTable))
                .Select(t => runtime.GetTypeByMethodTable(t.MethodTable)).OfType<ClrType>().Where(static t => t.IsValueType && !t.IsPrimitive)
                .Select(t => t.Methods.FirstOrDefault(m => m.Type == t)).OfType<ClrMethod>()
                .Select(m => MethodTableCheck.ChunkOf(runtime.DataTarget.DataReader, m.MethodDesc)).OfType<ulong>().Distinct()];
        }

        Assert.NotEmpty(groups);
        AnalysisReport report = Analyze(corpusCase, copy => Array.ForEach(groups, g => DumpMemory.Write(copy, g + offset, offset == 0 ? 0 : ulong.MaxValue)));

        Assert.DoesNotContain(report.Rules, static r => r.Outcome == RuleOutcome.Failed);
        Assert.Equal(RuleOutcome.Found, Assert.Single(report.Rules, static r => r.RuleId == "DM0003").Outcome);
        RuleRun profilers = Assert.Single(report.Rules, static r => r.RuleId == "DM0014");
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (profilers.Outcome, profilers.ReasonCode));
        Assert.Contains($"it lost methods of {library}", profilers.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The name of a generic type has those of the types that it is made with, and the runtime's library ends the process where the record
    /// of one is something else. ClrMD asks for the names of all types that it has come across.
    /// </summary>
    [Theory]
    [MemberData(nameof(BlockedPools))]
    public void What_generic_types_are_made_with_can_be_lost(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong[] parameters;
        using (OpenDump dump = corpusCase.Open())
        {
            IDataReader memory = dump.Runtime.DataTarget.DataReader;
            parameters = [.. dump.Runtime.BaseClassLibrary.EnumerateTypeDefToMethodTableMap().Where(t => memory.Read<uint>(t.MethodTable) is var flags && (flags & 0x8000_0030) == 0x30)
                .Select(t => memory.ReadPointer(memory.ReadPointer(memory.ReadPointer(t.MethodTable + (6 * sizeof(ulong)))))).Where(static t => (t & 2) != 0).Select(static t => t & ~2UL).Distinct()];
        }

        Assert.True(parameters.Length > 100, $"Only {parameters.Length} generic types have a parameter.");
        AnalysisReport report = Analyze(corpusCase, copy => Array.ForEach(parameters, p =>
        {
            DumpMemory.Write(copy, p, 0xe5f0c4c7da30902d);
            DumpMemory.Write(copy, p + sizeof(ulong), 0x7ff7ddd71529fb91);
        }));

        Assert.DoesNotContain(report.Rules, static r => r.Outcome == RuleOutcome.Failed);
        Assert.Equal(RuleOutcome.Found, Assert.Single(report.Rules, static r => r.RuleId == "DM0007").Outcome);
    }

    /// <summary>
    /// A damaged finalization queue can end anywhere, such as behind all memory of the process. What reads it ends all the same.
    /// </summary>
    [Theory]
    [MemberData(nameof(Leaks))]
    public async Task A_finalization_queue_without_an_end_is_read_as_far_as_the_dump_has_it(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong[] bounds, damaged;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrSubHeap heap = Assert.Single(dump.Runtime.Heap.SubHeaps);
            bounds = [.. heap.FinalizationPointers];
            damaged = [.. bounds.Select((b, i) => i < bounds.Length / 2 ? b : b + (1UL << 44))];
        }

        // ClrMD goes on for hours, and a check can't be cancelled meanwhile.
        AnalysisReport report = await Task.Run(() => Analyze(corpusCase, copy => DumpMemory.Replace(copy, (Bytes(bounds), Bytes(damaged)))), Cancellation).WaitAsync(TimeSpan.FromMinutes(3), Cancellation);

        Assert.DoesNotContain(report.Rules, static r => r.Outcome is RuleOutcome.Failed or RuleOutcome.Cancelled);
        Assert.Equal(RuleOutcome.Found, Assert.Single(report.Rules, static r => r.RuleId == "DM0100").Outcome);
        AssertNoHeapCheckIsSure(report, "it lacks a part of the runtime's finalization queue, so an object that waits there for its finalizer looks like garbage.");

        static byte[] Bytes(ulong[] addresses) => MemoryMarshal.AsBytes(addresses.AsSpan()).ToArray();
    }

    /// <summary>The runtime's tables of handles lead to their parts. What tells managed code from the runtime's own needs none of them.</summary>
    [Theory]
    [MemberData(nameof(FailedTasks))]
    public void A_crash_is_explained_when_the_parts_of_the_handle_tables_are_lost(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong[] parts;
        using (OpenDump dump = corpusCase.Open())
        {
            parts = [.. dump.Runtime.EnumerateClrNativeHeaps().Where(static h => h.Kind == NativeHeapKind.HandleTable).Select(static h => h.MemoryRange.Start)];
        }

        Assert.NotEmpty(parts);
        AnalysisReport report = OnDamaged(
            corpusCase,
            copy => DumpMemory.Replace(copy, [.. parts.Select(static p => (BitConverter.GetBytes(p), new byte[sizeof(ulong)]))]),
            copy => Assert.IsType<AnalysisCompleted>(AnalysisRunner.CreateDefault().Run(copy, new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0002" } }, Cancellation).Last().Value).Report);

        Assert.Equal(RuleOutcome.Found, Assert.Single(report.Rules, static r => r.RuleId == "DM0002").Outcome);
    }

    /// <summary>Where the metadata of a type gives it an empty name, the type has none, and the deadlock on objects of it is still one.</summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void A_deadlock_on_objects_whose_type_has_an_empty_name_is_found(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        string locked = corpusCase.Parsed.Expected.SelectMany(static e => e.Subjects).Single(static s => s.Kind == SubjectKind.Type).Id;
        ulong names;
        int bytes;
        using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation))
        {
            ClrType type = session.Runtime!.Heap.EnumerateObjects().First(o => o.Type?.DisplayName == locked).Type!;
            MetadataReader reader = new TokenLookup(session, session.Runtime).Reader(type.Module)!;
            // A row starts with the type's flags; the places of its name and its namespace follow (ECMA-335, II.22.37).
            int row = (type.MetadataToken & 0xffffff) - 1;
            names = type.Module.MetadataAddress + (ulong)(reader.GetTableMetadataOffset(TableIndex.TypeDef) + (row * reader.GetTableRowSize(TableIndex.TypeDef)) + 4);
            bytes = 2 * (reader.GetHeapSize(HeapIndex.String) > ushort.MaxValue ? sizeof(uint) : sizeof(ushort));
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Write(copy, names, new byte[bytes]));

        Finding deadlock = Assert.Single(report.Findings, static f => f.RuleId == "DM0003");
        Assert.Contains("an object whose type the dump lacks", deadlock.Message.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// A periodic timer that calls an object keeps it alive, whichever method it calls, so the objects count also where the dump lost the
    /// runtime's record of that method.
    /// </summary>
    [Theory]
    [MemberData(nameof(RunningTimers))]
    public void Objects_that_timers_keep_count_when_the_method_called_is_lost(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        const string Monitor = "DumpMiner.Corpus.Scenarios.Monitoring.IdleSessionMonitor";
        ulong group;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrMethod called = dump.Objects(Monitor).First().Type!.Methods.Single(static m => m.Name == "OnIdleCheck");
            group = Assert.NotNull(MethodTableCheck.ChunkOf(dump.Runtime.DataTarget.DataReader, called.MethodDesc));
        }

        string[] whole = Found(static _ => { });
        string[] damaged = Found(copy =>
        {
            // The next group of the type's methods, and how many this one has.
            DumpMemory.Write(copy, group + sizeof(ulong), 0xee3ec318ba850000);
            DumpMemory.Write(copy, group + (2 * sizeof(ulong)), 0xe782194ced4485d8);
        });

        Assert.Contains(whole, static m => m.Contains($"{Monitor}.OnIdleCheck ", StringComparison.Ordinal));
        Assert.Equal(whole.Select(static m => m.Replace($"{Monitor}.OnIdleCheck ", $"{Monitor}.? ", StringComparison.Ordinal)), damaged);

        string[] Found(Action<string> damage) => [.. Analyze(corpusCase, damage).Findings.Where(static f => f.RuleId == "DM0105").Select(static f => f.Message.Text)];
    }

    /// <summary>
    /// An array that would end behind the memory of its heap had its length overwritten. It does not count with that length, by which it
    /// would keep more alive than the process ever had.
    /// </summary>
    [Theory]
    [MemberData(nameof(Deadlocks))]
    public void An_array_with_an_impossible_length_keeps_nothing(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong array;
        using (OpenDump dump = corpusCase.Open())
        {
            ClrModule library = dump.Runtime.BaseClassLibrary;
            array = library.GetTypeByName("System.Environment")!.GetStaticFieldByName("s_commandLineArgs")!.ReadObject(library.AppDomain).Address;
        }

        Assert.NotEqual(0UL, array);
        (AnalysisReport report, TypeReport types) = OnDamaged(corpusCase, copy => DumpMemory.Write(copy, array + sizeof(ulong), int.MaxValue), copy =>
        {
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, Cancellation);
            return (AnalysisOf(copy, corpusCase), TypeReport.Read(session, new TypeOptions { Liveness = Liveness.All }, Cancellation));
        });

        RuleRun retention = Assert.Single(report.Rules, static r => r.RuleId == "DM0102");
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), (retention.Outcome, retention.ReasonCode));
        Assert.Contains("of its heap no object can be read", retention.Message!, StringComparison.Ordinal);
        Assert.InRange(types.AllObjects!.Live.Bytes + types.AllObjects.Dead.Bytes, 1, new FileInfo(corpusCase.DumpPath).Length);
    }

    /// <summary>
    /// How many groups of references a type's objects have is right before the type's record. ClrMD makes room for as many as the dump
    /// says each time that it comes to such an object.
    /// </summary>
    [Theory]
    [MemberData(nameof(Leaks))]
    public void The_objects_of_a_type_with_an_impossible_number_of_references_are_damaged(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is changed in a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        (_, ulong type) = LeakedObject(corpusCase);

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Write(copy, type - sizeof(ulong), 0x02000000));

        Assert.DoesNotContain(report.Rules, static r => r.Outcome == RuleOutcome.Failed);
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.DumpDamaged), Assert.Single(report.Rules, static r => r.RuleId == "DM0101") is var rule ? (rule.Outcome, rule.ReasonCode) : default);
    }

    /// <summary>The type that all others derive from leads to the heap: without it there is none to read, for which the runtime's library is not to blame.</summary>
    [Theory]
    [MemberData(nameof(UnhandledExceptions))]
    public void A_dump_without_the_type_of_all_objects_has_no_heap(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        var corpusCase = CorpusCase.Load(id);
        ulong type;
        using (OpenDump dump = corpusCase.Open())
        {
            type = dump.Runtime.Heap.ObjectType.MethodTable;
        }

        AnalysisReport report = Analyze(corpusCase, copy => DumpMemory.Hide(copy, [PagesOf(type, type + sizeof(ulong))]));

        Assert.Equal(RuntimeOpenError.NoManagedHeap, Assert.Single(report.Dump.Runtimes).ErrorCode);
    }

    private static (ulong Start, ulong End) Word(ulong address) => (address, address + sizeof(ulong));

    private static (ulong Start, ulong End) PagesOf(ulong start, ulong end) => (start & ~(PageSize - 1), (end + PageSize - 1) & ~(PageSize - 1));

    private static (ulong Address, ulong Type) LeakedObject(CorpusCase corpusCase)
    {
        string type = corpusCase.Facts["leakedType"]!.GetValue<string>();
        using OpenDump dump = corpusCase.Open();
        ClrObject leaked = dump.Objects(type).First();
        return (leaked.Address, leaked.Type!.MethodTable);
    }

    internal static AnalysisReport Analyze(CorpusCase corpusCase, Action<string> damage) => OnDamaged(corpusCase, damage, copy => AnalysisOf(copy, corpusCase));

    private static AnalysisReport AnalysisOf(string copy, CorpusCase corpusCase) =>
        Assert.IsType<AnalysisCompleted>(AnalysisRunner.CreateDefault().Run(copy, new AnalysisOptions { Dump = corpusCase.OpenOptions }, Cancellation).Last().Value).Report;

    private static T OnDamaged<T>(CorpusCase corpusCase, Action<string> damage, Func<string, T> read)
    {
        string copy = Path.Combine(Directory.CreateTempSubdirectory("dumpminer-damaged-").FullName, "dump.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            damage(copy);
            return read(copy);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(copy)!, recursive: true);
        }
    }
}
