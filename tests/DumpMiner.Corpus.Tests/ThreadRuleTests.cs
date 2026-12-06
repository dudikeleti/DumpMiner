// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;
using AnalysisSubject = DumpMiner.Analysis.Subject;

namespace DumpMiner.Tests.Corpus;

/// <summary>Checks the rules that read thread stacks against the labels and facts of every corpus dump.</summary>
public sealed class ThreadRuleTests
{
    private static readonly HashSet<string> ThreadRules = ["DM0002", "DM0003", "DM0004", "DM0005", "DM0006", "DM0007"];

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_rule_reports_its_expected_labels_and_nothing_unlabelled(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        AnalysisReport report = Analyze(corpusCase);

        Assert.Equal(ThreadRules.Order(StringComparer.Ordinal), report.Rules.Select(r => r.RuleId));
        Assert.All(report.Rules, run =>
        {
            var findings = report.Findings.Where(f => f.RuleId == run.RuleId).ToList();
            var expected = corpusCase.Expected.Where(l => l.Problem == run.Problem).ToList();
            var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(l => l.Problem == run.Problem).ToList();
            Assert.All(findings, finding => Assert.True(allowed.Exists(label => label.IsMatchedBy(finding)), $"{run.RuleId} reported an unlabelled finding: {finding.Message.Text}"));
            Assert.All(expected, label =>
            {
                if (!findings.Exists(label.IsMatchedBy))
                {
                    string threads = run.Problem is "deadlock" or "lock-contention" or "blocked-finalizer" ? DescribeLockWaits(corpusCase) : DescribeThreads(corpusCase);
                    Assert.Fail($"{run.RuleId} missed {label.Problem} [{string.Join(", ", label.Subjects)}]: {run.Message}{Environment.NewLine}{threads}");
                }
            });
            RuleOutcome outcome = findings.Count > 0 ? RuleOutcome.Found
                : run is { RuleId: "DM0007", Message: not RuleSupport.NoThreadPoolThreads } && corpusCase.IsNetFramework ? RuleOutcome.NotApplicable
                : RuleOutcome.RuledOut;
            Assert.Equal(outcome, run.Outcome);
        });
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Deadlock_evidence_shows_who_holds_and_who_waits(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Problem != "deadlock")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        if (report.Findings.SingleOrDefault(f => f.RuleId == "DM0003") is not { } deadlock)
        {
            Assert.Fail($"DM0003: {report.Rules.Single(r => r.RuleId == "DM0003").Message}{Environment.NewLine}{DescribeLockWaits(corpusCase)}");
            return;
        }

        var table = Assert.IsType<LockTableEvidence>(report.Evidence[deadlock.EvidenceIds[0]]);
        var threads = corpusCase.Facts["threads"]!.AsArray().Select(t => t!["managedThreadId"]!.GetValue<int>()).ToList();
        Assert.Equal(threads.Count, table.Locks.Count);
        Assert.All(table.Locks, entry =>
        {
            Assert.Equal(corpusCase.Facts["lockType"]!.GetValue<string>(), entry.LockObject.Type);
            Assert.NotNull(entry.Owner);
            ThreadRef waiter = Assert.Single(entry.Waiters);
            Assert.NotEqual(entry.Owner.ManagedThreadId, waiter.ManagedThreadId);
        });
        Assert.Equal(threads.Order(), table.Locks.Select(l => l.Owner!.ManagedThreadId).Order());
        Assert.Equal(threads.Order(), table.Locks.Select(l => l.Waiters[0].ManagedThreadId).Order());
        Assert.Equal(VerdictKind.Diagnosed, report.Verdict.Kind);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void An_unhandled_exception_on_linux_is_tied_to_the_signal_that_ended_the_process(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Problem != "unhandled-exception" || corpusCase.Labels["dump"]!["os"]!.GetValue<string>() != "linux")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        Finding crash = Assert.Single(report.Findings, f => f.RuleId == "DM0002");
        Assert.Equal(Confidence.High, crash.Confidence);
        var signal = Assert.IsType<CrashEvidence>(report.Evidence[crash.EvidenceIds[0]]);
        Assert.Equal(6, signal.Signal);
        Assert.Contains(AnalysisSubject.Type(corpusCase.Facts["exceptionType"]!.GetValue<string>()), crash.Subjects);
        Assert.Contains(AnalysisSubject.Method(corpusCase.Facts["throwingMethod"]!.GetValue<string>()), crash.Subjects);
    }

    // Only Linux dumps carry a crash record, so the stack path that Windows and macOS rely on is run on every OS.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Without_a_crash_record_the_stacks_find_the_thread_that_crashed(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        var crashes = corpusCase.Expected.Where(l => l.Problem == "unhandled-exception").ToList();
        if (crashes.Count == 0)
        {
            return;
        }

        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);
        var rule = new UnhandledExceptionRule();
        var context = new RuleContext(new AnalysisState(session.Summary, session.Runtime!, TestContext.Current.CancellationToken), rule.Descriptor);

        RuleResult result = UnhandledExceptionRule.FromStacks(context, TestContext.Current.CancellationToken);

        var findings = Assert.IsType<Detected>(result.Value).Findings;
        Assert.All(findings, finding => Assert.Contains(crashes, label => label.IsMatchedBy(finding)));
        Assert.All(crashes, label => Assert.Contains(findings, label.IsMatchedBy));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Starvation_is_found_or_ruled_out_on_counts_and_names_sync_over_async_as_its_cause(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Problem != "sync-over-async")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        // The labels tolerate starvation: a pool thread can be between work items at the instant of the dump. The
        // queues must still be read, and a finding must be linked to the blocking that causes it.
        Finding blocking = Assert.Single(report.Findings, f => f.RuleId == "DM0006");
        RuleRun run = report.Rules.Single(r => r.RuleId == "DM0007");
        if (report.Findings.SingleOrDefault(f => f.RuleId == "DM0007") is not { } starvation)
        {
            bool ruledOutOnThreads = run.Outcome == RuleOutcome.RuledOut && run.Message!.Contains("Queued work items: ", StringComparison.Ordinal)
                && !run.Message.StartsWith("No work item", StringComparison.Ordinal);
            Assert.True(ruledOutOnThreads, $"DM0007: {run.Outcome}: {run.Message}{Environment.NewLine}{DescribeThreads(corpusCase)}");
            return;
        }

        Assert.Contains(new CausalLink { From = blocking.Id, To = starvation.Id, Relation = CausalRelation.Causes }, report.Links);
        var queued = Assert.IsType<CounterEvidence>(report.Evidence[starvation.EvidenceIds[0]]);
        Assert.Equal("queued-work-items", queued.Name);
        Assert.InRange(queued.Value, 1, corpusCase.Facts["queuedWorkItems"]!.GetValue<int>());
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Starvation_is_inconclusive_when_a_heap_walk_can_miss_objects(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Problem != "sync-over-async")
        {
            return;
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: cancellationToken);
        DumpSummary partial = session.Summary with { Runtimes = [.. session.Summary.Runtimes.Select(r => r with { ManagedHeapWalkable = false })] };
        var rule = new ThreadPoolStarvationRule();

        RuleResult result = rule.Evaluate(new RuleContext(new AnalysisState(partial, session.Runtime!, cancellationToken), rule.Descriptor), cancellationToken);

        Assert.Equal(OutcomeReason.HeapNotInDump, Assert.IsType<Inconclusive>(result.Value).Code);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_runtime_marks_only_the_exception_of_a_crash_unhandled(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        IReadOnlyDictionary<ulong, DispatchedException>? exceptions = ExceptionTracker.TryRead(dump.Runtime);
        if (corpusCase.IsNetFramework || corpusCase.RuntimeMajorVersion < 11)
        {
            Assert.Null(exceptions);
            return;
        }

        bool crash = corpusCase.Labels["dump"]!["trigger"]!.GetValue<string>() == "crash";
        Assert.NotNull(exceptions);
        Assert.Equal(crash ? 1 : 0, exceptions.Values.Count(e => e.Unhandled));
        if (crash)
        {
            DispatchedException marked = exceptions.Values.Single(e => e.Unhandled);
            AnalysisReport report = Analyze(corpusCase);
            Finding finding = Assert.Single(report.Findings, f => f.RuleId == "DM0002");
            Assert.Equal(Confidence.High, finding.Confidence);
            List<Evidence> cited = [.. finding.EvidenceIds.Select(e => report.Evidence[e])];
            CrashEvidence crashEvidence = Assert.Single(cited.OfType<CrashEvidence>());
            Assert.True(crashEvidence.Unhandled);

            // A null dereference raises an access violation; a throw statement raises the runtime's managed exception code.
            bool nullDereference = corpusCase.Facts["exceptionType"]!.GetValue<string>() == "System.NullReferenceException";
            Assert.Equal(nullDereference ? "0xc0000005" : "0xe0434352", crashEvidence.ExceptionCode);
            Assert.Equal(Hex.Address(marked.Object), Assert.Single(cited.OfType<ExceptionEvidence>()).Exception.Address);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Without_stack_roots_the_stack_memory_names_the_locks_the_roots_name(string id)
    {
        // ClrMD can leave out a frame's stack roots, and the stack memory then stands in for them: it must name the
        // owned lock the roots name, and never a lock they do not.
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var stacks = new ThreadStacks(dump.Runtime, cancellationToken);
        var rooted = new LockTable(dump.Runtime, stacks.Activities, cancellationToken);
        var rootless = new LockTable(dump.Runtime, stacks.Activities, static _ => [], cancellationToken);

        int recovered = 0;
        foreach (ThreadActivity activity in stacks.Activities.Where(a => a.Blocking == Blocking.Lock))
        {
            string? fromRoots = rooted.LockInStackRoots(activity);
            string? fromMemory = rootless.WaitedBy(activity.Thread)?.LockObject.Address;
            if (fromMemory is not null)
            {
                Assert.Equal(fromRoots, fromMemory);
            }

            if (fromRoots is not null && rooted.WaitedBy(activity.Thread) is { Owner: not null } waited && waited.LockObject.Address == fromRoots)
            {
                Assert.Equal(fromRoots, fromMemory);
                recovered++;
            }
        }

        Assert.Equal(rooted.Deadlocks.Count, rootless.Deadlocks.Count);
        Assert.True(!corpusCase.Facts.ContainsKey("lockType") || recovered > 0, "A lock case had no lock wait to check.");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_calling_frame_with_stack_roots_but_no_lock_leaves_its_thread_out(string id) =>
        LeaveOutThreadsWithLocklessCallerRoots(CorpusCase.Load(id));

    [Fact]
    public void Some_lock_case_has_a_calling_frame_with_stack_roots_but_no_lock()
    {
        // Otherwise the theory above checks nothing. How many calling frames qualify depends on the runtime and OS.
        int leftOut = CorpusCase.Ids().Select(row => CorpusCase.Load(row.Data)).Where(c => c.Facts.ContainsKey("lockType")).Sum(LeaveOutThreadsWithLocklessCallerRoots);

        Assert.NotEqual(0, leftOut);
    }

    /// <summary>
    /// Keeps only the calling frame's stack roots that are not locks: the stack memory stands in only for a calling frame
    /// without roots, so each such thread must be left out instead of guessed from stack memory. Returns how many were.
    /// </summary>
    private static int LeaveOutThreadsWithLocklessCallerRoots(CorpusCase corpusCase)
    {
        using OpenDump dump = corpusCase.Open();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var stacks = new ThreadStacks(dump.Runtime, cancellationToken);
        HashSet<ulong> heldMonitors = [.. dump.Runtime.Heap.EnumerateSyncBlocks().Where(s => s.IsMonitorHeld).Select(s => s.Object)];
        Dictionary<ulong, ulong> callerStackPointers = stacks.Activities
            .Where(a => a.Blocking == Blocking.Lock && a.CallerIndex >= 0)
            .ToDictionary(a => a.Thread.Address, a => a.Frames[a.CallerIndex].StackPointer);
        var lockless = new LockTable(dump.Runtime, stacks.Activities, LocklessCallerRoots, cancellationToken);

        int leftOut = 0;
        foreach (ThreadActivity activity in stacks.Activities.Where(a => callerStackPointers.ContainsKey(a.Thread.Address)))
        {
            if (LocklessCallerRoots(activity.Thread).Any())
            {
                Assert.Null(lockless.WaitedBy(activity.Thread));
                Assert.Contains(activity.Thread, lockless.UnknownWaiters);
                leftOut++;
            }
        }

        return leftOut;

        IEnumerable<ClrStackRoot> LocklessCallerRoots(ClrThread thread) => thread.EnumerateStackRoots().Where(root =>
            root.StackFrame?.StackPointer == callerStackPointers.GetValueOrDefault(thread.Address) &&
            root.Object.Type?.Name != "System.Threading.Lock" && !heldMonitors.Contains(root.Object.Address));
    }

    /// <summary>The state and innermost frames of the threads the rules look at, so that a failure on CI shows what the dump holds.</summary>
    private static string DescribeThreads(CorpusCase corpusCase)
    {
        const ClrThreadState PoolThread = ClrThreadState.TS_TPWorkerThread | ClrThreadState.TS_CompletionPortThread;
        using OpenDump dump = corpusCase.Open();
        return string.Join(Environment.NewLine, dump.Runtime.Threads
            .Where(t => t.IsAlive && (t.CurrentException is not null || t.IsFinalizer || (t.State & PoolThread) != 0))
            .Select(t => $"  thread {t.ManagedThreadId} [{t.State}]{(t.CurrentException is { } e ? $" throwing {e.Type?.Name}" : "")}: "
                + string.Join(" < ", t.EnumerateStackTrace().Take(10).Select(Describe))));
    }

    /// <summary>
    /// The frames and stack roots of the threads blocked in Monitor or System.Threading.Lock, with the owner field of
    /// each lock, so that a failure on CI shows which lock a thread waits for.
    /// </summary>
    private static string DescribeLockWaits(CorpusCase corpusCase)
    {
        using OpenDump dump = corpusCase.Open();
        var lines = new List<string>();
        foreach (ClrThread thread in dump.Runtime.Threads.Where(t => t.IsAlive))
        {
            var frames = thread.EnumerateStackTrace().Take(40).ToList();
            if (!frames.Exists(f => f.Method?.Type.Name is "System.Threading.Lock" or "System.Threading.Monitor"))
            {
                continue;
            }

            lines.Add($"  thread {thread.ManagedThreadId} (OS {thread.OSThreadId}, {thread.State}):");
            lines.AddRange(frames.Select((f, i) => $"    #{i} sp={f.StackPointer:x} {Describe(f)}"));
            foreach (ClrStackRoot root in thread.EnumerateStackRoots())
            {
                ClrObject obj = root.Object;
                string owner = obj.Type?.Name == "System.Threading.Lock" && obj.Type.GetFieldByName("_owningThreadId") is { } field
                    ? $" _owningThreadId={(field.ElementType == ClrElementType.UInt64 ? field.Read<ulong>(obj.Address, interior: false) : field.Read<uint>(obj.Address, interior: false))} ({field.ElementType})"
                    : "";
                lines.Add($"    root sp={root.StackFrame?.StackPointer:x} {root.StackFrame?.Method?.Name} -> {obj.Type?.Name} {obj.Address:x}{owner}");
            }
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string Describe(ClrStackFrame frame) =>
        frame.Method is { } method ? $"{method.Type.Name}.{method.Name}" : $"[{frame.FrameName ?? frame.Kind.ToString()}]";

    private static AnalysisReport Analyze(CorpusCase corpusCase) =>
        AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { RuleIds = ThreadRules }, TestContext.Current.CancellationToken);
}
