// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Globalization;
using System.Reflection.Metadata;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Native;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;
using AnalysisSubject = DumpMiner.Analysis.Subject;

namespace DumpMiner.Tests.Corpus;

/// <summary>Checks the rules that read thread stacks against the labels and facts of every corpus dump.</summary>
public sealed class ThreadRuleTests
{
    private static readonly HashSet<string> ThreadRules = ["DM0002", "DM0003", "DM0004", "DM0005", "DM0006", "DM0007", "DM0013"];

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public static TheoryData<string> Variants => CorpusCase.VariantIds();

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
            (RuleOutcome, OutcomeReason?) outcome = findings.Count > 0 ? (RuleOutcome.Found, null)
                : run is { RuleId: "DM0007", Message: not RuleSupport.NoThreadPoolThreads } && corpusCase.IsNetFramework ? (RuleOutcome.Inconclusive, OutcomeReason.RuntimeNotSupported)
                : CorpusCase.NeedsNativeFrames(run) ? (RuleOutcome.Inconclusive, OutcomeReason.PlatformNotSupported)
                : (RuleOutcome.RuledOut, null);
            Assert.Equal(outcome, (run.Outcome, run.ReasonCode));
        });
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Deadlock_evidence_shows_who_holds_and_who_waits(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Problem != "deadlock" || corpusCase.Scenario is "deadlock-mixed-waits" or "deadlock-through-signals" or "deadlock-lock-and-tasks")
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

        // Lock contention must not read as denying the deadlock that DM0003 reports.
        Assert.Equal("Every thread that waits for a lock is in a deadlock, which is reported as a deadlock, not as contention.", report.Rules.Single(r => r.RuleId == "DM0004").Message);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_that_wait_for_a_busy_lock_are_not_called_deadlocked_and_the_reason_names_the_owner(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "busy-lock")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        RuleRun deadlock = report.Rules.Single(r => r.RuleId == "DM0003");
        int owner = corpusCase.Facts["owner"]!["managedThreadId"]!.GetValue<int>();
        Assert.Equal(RuleOutcome.RuledOut, deadlock.Outcome);
        Assert.Matches(
            $@"^[1-6] threads? waits? for a lock held by thread {owner}, which does not wait for a lock, so (it continues|they continue) once the lock is released\.",
            deadlock.Message);

        // The contention finding answers the first question its reader asks.
        Finding contention = report.Findings.Single(f => f.RuleId == "DM0004");
        Assert.EndsWith(
            string.Create(CultureInfo.InvariantCulture, $"held by thread {owner}. The dump shows no deadlock: that thread waits for no other, so they continue once it releases the lock."),
            contention.Message.Text);
    }

    // What the thread that holds the lock waits for needs no lock here, which the dump cannot show. So no rule may say that
    // the threads continue, and both say what the owner waits for.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_whose_lock_is_held_over_a_task_are_not_told_that_nothing_is_deadlocked(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "lock-held-over-task")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        int owner = corpusCase.Facts["owner"]!["managedThreadId"]!.GetValue<int>();
        string method = corpusCase.Facts["owner"]!["method"]!.GetValue<string>();
        Finding contention = report.Findings.Single(f => f.RuleId == "DM0004");
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"4 threads wait for the lock on {corpusCase.Facts["lockType"]!.GetValue<string>()}, held by thread {owner}. That thread itself waits for a task, in {method}: if the task needs this lock, the threads are deadlocked."),
            contention.Message.Text);
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"4 threads wait for a lock, and no circle of locks holds them, but the waits lead to thread {owner}, which itself waits for a task. The dump does not show that what ends that wait needs one of the locks; if it does, the threads are deadlocked."),
            report.Rules.Single(r => r.RuleId == "DM0003").Message);

        // The verdict of a dump without a finding repeats this one.
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"4 threads wait for a lock, and the waits lead to thread {owner}, which itself waits for a task: if what ends that wait needs one of the locks, the threads are deadlocked."),
            report.Rules.Single(r => r.RuleId == "DM0003").Notable);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_that_wait_for_the_tasks_and_locks_of_each_other_are_deadlocked(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "deadlock-lock-and-tasks")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        int owner = corpusCase.Facts["owner"]!["managedThreadId"]!.GetValue<int>();
        string lockType = corpusCase.Facts["lockType"]!.GetValue<string>();
        Finding deadlock = report.Findings.Single(f => f.RuleId == "DM0003");
        Match waits = Regex.Match(deadlock.Message.Text, @"^Threads (\d+) and (\d+) wait for each other in a cycle, so none of them can continue: (.+); (.+)\.$");
        Assert.True(waits.Success, deadlock.Message.Text);
        int[] threads = [int.Parse(waits.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(waits.Groups[2].Value, CultureInfo.InvariantCulture)];
        int booking = Assert.Single(threads, t => t != owner);
        Assert.Contains(booking, corpusCase.Facts["waiters"]!.AsArray().Select(w => w!["managedThreadId"]!.GetValue<int>()));
        Assert.Equal(
            [
                string.Create(CultureInfo.InvariantCulture, $"thread {booking} waits for the lock on {lockType} that thread {owner} holds"),
                string.Create(CultureInfo.InvariantCulture, $"thread {owner} waits for a task that thread {booking} runs"),
            ],
            new[] { waits.Groups[3].Value, waits.Groups[4].Value }.OrderBy(w => w.Contains("task", StringComparison.Ordinal)));
        Assert.Equal(Confidence.High, deadlock.Confidence);
        Assert.Equal(VerdictKind.Diagnosed, report.Verdict.Kind);
        Assert.DoesNotContain(report.Findings, f => f.RuleId == "DM0004");
        Assert.Equal("Every thread that waits for a lock is in a deadlock, which is reported as a deadlock, not as contention.", report.Rules.Single(r => r.RuleId == "DM0004").Message);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_deadlock_names_what_each_of_its_threads_waits_for(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario is not ("deadlock-mixed-waits" or "deadlock-through-signals"))
        {
            return;
        }

        AssertCirclesFound(corpusCase, Analyze(corpusCase));
    }

    // On Windows, .NET 11's Thread.Join waits for a copy of the operating system's handle of the thread, so nothing but the
    // calling method has the thread; its address can be left in the stack's memory, which differs from one run to the next.
    // Elsewhere the thread's event names it. A copy of the dump without either has only what the calling method has, which
    // for PaperUse is nothing: it joins the thread that another method returns.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_deadlock_through_a_join_is_found_by_the_method_that_joins(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario is not ("deadlock-mixed-waits" or "deadlock-through-signals") || corpusCase.RuntimeMajorVersion < 11)
        {
            return;
        }

        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Only a Linux core and a Windows minidump can be written to.");
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            LeaveJoinedToCallers(corpusCase, copy);

            AssertCirclesFound(corpusCase, AnalysisRunner.CreateDefault().Analyze(copy, new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = ThreadRules }, TestContext.Current.CancellationToken), mayMiss: "PaperUse");
        }
        finally
        {
            File.Delete(copy);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_join_that_only_missing_code_could_explain_is_said_to_be_unchecked(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "deadlock-mixed-waits" || corpusCase.RuntimeMajorVersion < 11)
        {
            return;
        }

        using var without = new DumpWithoutCode(corpusCase);
        LeaveJoinedToCallers(corpusCase, without.Path);

        AnalysisReport report = AnalysisRunner.CreateDefault().Analyze(without.Path, new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = ThreadRules }, TestContext.Current.CancellationToken);

        int joins = corpusCase.Facts["circles"]!.AsArray().SelectMany(static c => c!["threads"]!.AsArray()).Single(static t => t!["name"]!.GetValue<string>() == "CourierStop")!["managedThreadId"]!.GetValue<int>();
        CounterEvidence notChecked = Assert.Single(report.Evidence.Values.OfType<CounterEvidence>(), static e => e.Name == "joins-not-checked");
        Assert.Equal(
            $"Thread {joins} waits for another thread to end, and a deadlock through it is not reported: neither the dump nor this machine has the code of DumpMiner.Corpus.dll, which would show which one that is",
            notChecked.Title);
    }

    // Takes out of a copy of a dump what tells whom a thread joins, but for what the methods that call Thread.Join have.
    private static void LeaveJoinedToCallers(CorpusCase corpusCase, string copy)
    {
        List<ulong> named = [];
        using (OpenDump dump = corpusCase.Open())
        {
            ClrObject[] objects = [.. ThreadObjects.Read(dump.Runtime, dump.Runtime.EnumerateHandles(), onlyRunning: true, TestContext.Current.CancellationToken).Values];
            HashSet<ulong> addresses = [.. objects.Select(static o => o.Address)];
            named.AddRange(objects.SelectMany(static o => o.Type!.Fields.Where(static f => f.Type?.Name == "System.Threading.ManualResetEvent").Select(f => f.GetAddress(o.Address))));
            ThreadActivity[] joining = [.. new ThreadStacks(dump.Runtime, dac: null, TestContext.Current.CancellationToken).Activities.Where(static a => a.Blocking == Blocking.Join)];
            Assert.NotEmpty(joining);
            foreach (ThreadActivity activity in joining)
            {
                ulong caller = activity.Frames[activity.CallerIndex].StackPointer;
                named.AddRange(activity.ReadCallStack<ulong[]>(dump.Runtime.DataTarget.DataReader, (stack, start) =>
                {
                    List<ulong> left = [];
                    for (int at = 0; at + sizeof(ulong) <= stack.Length && start + (ulong)at < caller; at += sizeof(ulong))
                    {
                        if (addresses.Contains(BitConverter.ToUInt64(stack[at..])))
                        {
                            left.Add(start + (ulong)at);
                        }
                    }

                    return [.. left];
                }) ?? []);
            }
        }

        named.ForEach(address => DumpMemory.Write(copy, address, 0));
    }

    // Where another of the method's variables could be taken for the one that has the thread, its frame can't tell.
    [Theory]
    [MemberData(nameof(Cases))]
    public void What_a_method_joins_is_read_from_its_code_only_where_its_frame_can_tell_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "deadlock-through-signals")
        {
            return;
        }

        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        var code = new CodeReader(session, runtime);
        var signals = new SignalCode(session, runtime);
        ClrModule module = runtime.EnumerateModules().First(static m => Path.GetFileName(m.Name) == "DumpMiner.Corpus.dll");
        MetadataReader reader = code.Reader(module)!;
        TypeDefinition shift = reader.GetTypeDefinition(reader.TypeDefinitions.Single(
            h => reader.GetTypeDefinition(h) is var type && reader.GetString(type.Name) == "Shift" && reader.GetString(type.Namespace) == "DumpMiner.Corpus.Scenarios.PrintShop"));

        (string, string?)[] joined =
        [
            .. shift.GetMethods().Select(h => (Name: reader.GetString(reader.GetMethodDefinition(h).Name), Handle: h))
                .Where(static m => m.Name.StartsWith("End", StringComparison.Ordinal)).OrderBy(static m => m.Name, StringComparer.Ordinal)
                .Select(m => (m.Name, signals.JoinedOn(code.Method(module, reader, m.Handle)!) is { } fields ? string.Join('.', fields.Select(static f => f.Name)) : null)),
        ];

        Assert.Equal(
            [
                ("End", "<printer>P"),
                ("EndAfter", null),
                ("EndAll", null),
                ("EndBoth", null),
                ("EndFirst", null),
                ("EndNext", "<Next>k__BackingField.<printer>P"),
                ("EndOne", ""),
                ("EndPorter", "s_porter"),
            ],
            joined);
    }

    private static void AssertCirclesFound(CorpusCase corpusCase, AnalysisReport report, string? mayMiss = null)
    {
        var circles = corpusCase.Facts["circles"]!.AsArray()
            .Select(c => c!["threads"]!.AsArray().Select(t => (Name: t!["name"]!.GetValue<string>(), Id: t["managedThreadId"]!.GetValue<int>())).ToArray())
            .ToList();
        List<Finding> findings = [.. report.Findings.Where(f => f.RuleId == "DM0003")];
        if (findings.Count < circles.Count)
        {
            circles.RemoveAll(c => Array.Exists(c, t => t.Name == mayMiss));
        }

        Assert.True(circles.Count == findings.Count, $"{findings.Count} of {circles.Count}: {string.Join(Environment.NewLine, findings.Select(static f => f.Message.Text))}{Environment.NewLine}{DescribeThreads(corpusCase)}");
        Assert.All(circles, circle =>
        {
            // A message starts at the lowest thread ID and goes on to the thread that each one waits for.
            int first = Array.FindIndex(circle, t => t.Id == circle.Min(o => o.Id));
            (string Name, int Id)[] threads = [.. circle[first..], .. circle[..first]];
            string[] ids = [.. threads.Select(t => t.Id.ToString(CultureInfo.InvariantCulture))];
            string list = $"{string.Join(", ", ids[..^1])} and {ids[^1]}";
            IEnumerable<string> waits = threads.Select((t, i) => $"thread {ids[i]} waits for {WaitOf(t.Name, ids[(i + 1) % ids.Length])}");

            // StockCount gives up after half an hour.
            bool ends = circle.Any(t => t.Name == "StockCount");
            string outcome = ends ? "none of them can continue unless a wait times out or is canceled" : "none of them can continue";
            Finding finding = Assert.Single(findings, f => f.Message.Text == $"Threads {list} wait for each other in a cycle, so {outcome}: {string.Join("; ", waits)}.");

            // What FoldClear and DeskPack wait for does not record who gives it: the code does.
            bool sure = !ends && circle.All(static t => t.Name is not ("FoldClear" or "DeskPack"));
            Assert.Equal(sure ? Confidence.High : Confidence.Medium, finding.Confidence);
            Assert.Equal(sure, finding.Doubt is null);
            List<Evidence> evidence = [.. finding.EvidenceIds.Select(e => report.Evidence[e])];
            Assert.Equal(threads.Select(t => t.Id).Order(), evidence.OfType<ThreadGroupEvidence>().SelectMany(e => e.Threads).Select(t => t.ManagedThreadId).Order());
            Assert.Equal(circle.Any(static t => t.Name is "LedgerClose" or "BookClose") ? 1 : 0, evidence.OfType<ObjectPathEvidence>().Count());
        });
        Assert.Equal(VerdictKind.Diagnosed, report.Verdict.Kind);
        Assert.Equal("Every thread that waits for a lock is in a deadlock, which is reported as a deadlock, not as contention.", report.Rules.Single(r => r.RuleId == "DM0004").Message);

        static string WaitOf(string waiter, string on) => waiter switch
        {
            "PriceChange" => $"the lock on System.Collections.Generic.List<System.String> that thread {on} holds",
            "AuditClose" or "ListChange" => $"a ReaderWriterLockSlim that thread {on} holds",
            "PressFinish" => $"a cancellation callback that thread {on} runs",
            "PressCancel" => $"the lock on System.Object that thread {on} holds",
            "CourierStop" => $"thread {on} to end",
            "CourierWorker" => $"the lock on System.Collections.Generic.Queue<System.String> that thread {on} holds",
            "LedgerClose" => $"a task that continues one that thread {on} runs",
            "LedgerWrite" => $"the lock on System.Collections.Generic.List<System.Decimal> that thread {on} holds",
            "ListPrint" or "StockCount" => $"a task that thread {on} runs",
            "ListCover" => $"a ReaderWriterLockSlim that lets thread {on} write first",
            "StockCounter" or "BookIndex" => $"the lock on System.Collections.Generic.Dictionary<System.String, System.Int32> that thread {on} holds",
            "FontUse" or "PaperUse" or "DeskClose" => $"thread {on} to end",
            "FontReader" => $"the static constructor of DumpMiner.Corpus.Scenarios.PrintShop.Fonts, which thread {on} runs",
            "PaperReader" => $"the static constructor of DumpMiner.Corpus.Scenarios.PrintShop.Papers, which thread {on} runs",
            "FoldClear" => $"the signal of DumpMiner.Corpus.Scenarios.PrintShop.FoldingMachine._stopped, which only DumpMiner.Corpus.Scenarios.PrintShop.FoldingMachine.Stop gives, on thread {on}",
            "DeskPack" => $"the signal of DumpMiner.Corpus.Scenarios.PrintShop.PackingDesk._books, which only DumpMiner.Corpus.Scenarios.PrintShop.PackingDesk.Put gives, on thread {on}",
            "FoldStop" => $"the lock on System.Collections.Generic.List<System.String> that thread {on} holds",
            "BookClose" => $"a task that is not done before a child task that thread {on} runs",
            _ => throw new ArgumentOutOfRangeException(nameof(waiter), waiter, null),
        };
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_that_wait_for_the_writer_of_a_reader_writer_lock_are_contention(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "writer-lock-contention")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        // One is held to write; the other in upgradeable mode, in which no second thread can enter it.
        static string Contention(int waiters, JsonNode owner) => string.Create(
            CultureInfo.InvariantCulture,
            $"{waiters} threads wait for the lock on System.Threading.ReaderWriterLockSlim, held by thread {owner["managedThreadId"]!.GetValue<int>()}. The dump shows no deadlock: that thread waits for no other, so they continue once it releases the lock.");

        Assert.Equal([Contention(8, corpusCase.Facts["owner"]!), Contention(5, corpusCase.Facts["upgradeable"]!["owner"]!)], report.Findings.Select(static f => f.Message.Text));
        Assert.Equal(
            "13 threads wait for another thread, but following each wait to the thread it is for never comes back to the same thread.",
            report.Rules.Single(r => r.RuleId == "DM0003").Message);
    }

    // .NET 11 records the thread that holds a Mutex outside Windows, where .NET waits in code of its own.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_that_wait_for_a_mutex_are_contention_and_those_that_wait_for_an_event_are_not(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        (string Waiters, string? Lead)? expected = corpusCase.Scenario switch
        {
            "named-mutex-contention" => ("6 threads wait for the lock on System.Threading.Mutex", null),
            "mutex-contention" => ("5 threads wait for the lock on System.Threading.Mutex", ", but thread {0} is in the same method and does not wait for it"),
            "event-workers" => ("", null),
            _ => null,
        };
        if (expected is not { } message)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        if (message.Waiters.Length == 0)
        {
            Assert.Empty(report.Findings);
            Assert.Equal("No thread waits for a lock.", report.Rules.Single(static r => r.RuleId == "DM0004").Message);
            return;
        }

        int owner = corpusCase.Facts["owner"]!["managedThreadId"]!.GetValue<int>();
        string rest = corpusCase.RuntimeMajorVersion >= 11 && !OperatingSystem.IsWindows()
            ? string.Create(CultureInfo.InvariantCulture, $", held by thread {owner}. The dump shows no deadlock: that thread waits for no other, so they continue once it releases the lock.")
            : $", in {corpusCase.Facts["waitingMethod"]!.GetValue<string>()}. The dump does not show which thread holds it{string.Format(CultureInfo.InvariantCulture, message.Lead ?? "", owner)}.";
        Assert.Equal(message.Waiters + rest, Assert.Single(report.Findings).Message.Text);
    }

    // A semaphore has no owner. What tells one that is used as a lock from one that announces work or counts places is the code.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_that_wait_for_a_semaphore_are_contention_only_when_it_is_used_as_a_lock(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario is not ("semaphore-lock-contention" or "semaphore-workers"))
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        if (corpusCase.Scenario == "semaphore-workers")
        {
            Assert.Empty(report.Findings);
            Assert.Equal("No thread waits for a lock.", report.Rules.Single(static r => r.RuleId == "DM0004").Message);
            return;
        }

        string Contention(string queue) => string.Create(
            CultureInfo.InvariantCulture,
            $"{corpusCase.Facts[queue]!["waiters"]!.AsArray().Count} threads wait for the lock on System.Threading.SemaphoreSlim, in {corpusCase.Facts[queue]!["waitingMethod"]!.GetValue<string>()}. The dump does not show which thread holds it, but thread {corpusCase.Facts[queue]!["inside"]!.GetValue<int>()} is in the same method and does not wait for it.");

        Assert.Equal([Contention("machine"), Contention("scale")], report.Findings.Select(static f => f.Message.Text));
    }

    // A call that a program makes often is compiled again, with the calls inside it in one piece, so the frames that name the wait can be gone.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_that_wait_in_optimized_code_wait(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "hot-waits")
        {
            return;
        }

        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);
        Dictionary<int, ThreadActivity> activities = new ThreadStacks(session.Runtime!, dac: null, TestContext.Current.CancellationToken).Activities.ToDictionary(static a => a.Thread.ManagedThreadId);

        Assert.All(corpusCase.Facts["waits"]!.AsArray(), wait =>
        {
            ThreadActivity activity = activities[wait!["managedThreadId"]!.GetValue<int>()];
            string kind = activity.WaitsForTask ? "task" : activity.Blocking.ToString().ToLowerInvariant();
            Assert.True(kind == wait["kind"]!.GetValue<string>(), $"{kind} instead of {wait["kind"]}: {string.Join(" < ", activity.Frames.Take(8).Select(static f => f.Method?.Signature ?? f.FrameName))}");
        });
    }

    // A thread releases a Lock before the next one takes it, so a dump of a busy one can show threads that wait and no owner.
    // The owner of the lock of busy-lock is taken out of the memory here, as the release does.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_busy_lock_that_passes_from_one_thread_to_the_next_is_contention(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "busy-lock" || corpusCase.RuntimeMajorVersion < 11)
        {
            return;
        }

        using OpenDump dump = corpusCase.Open();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        ClrObject held = Assert.Single(dump.Heap.EnumerateObjects(), o => o.Type?.DisplayName == "System.Threading.Lock" && ThreadingLockState.Read(dump.Heap, o.Address) is { OwnerId: not 0, Waiters: > 0 });
        ClrInstanceField owner = held.Type!.GetFieldByName("_owningThreadId")!;
        using var released = corpusCase.Open(new WithZeroAt(dump.Runtime.DataTarget.DataReader, owner.GetAddress(held.Address), owner.Size));

        var locks = new LockTable(released.Runtime, dac: null, new ThreadStacks(released.Runtime, dac: null, cancellationToken).Activities, cancellationToken);

        ContendedLock busy = Assert.Single(locks.Locks);
        Assert.Null(busy.Owner);
        Assert.True(busy.ChangesHands);
        Assert.Equal(6, busy.Waiters.Count);
    }

    // The thread still holds the exception that its catch block caught when native code crashes there. The signal is not the
    // one of an exception that no code caught, so the exception did not end the process.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_native_crash_in_a_catch_block_is_not_taken_for_the_exception_that_the_block_caught(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "native-crash-in-catch")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        JsonObject facts = corpusCase.Facts;
        Finding finding = Assert.Single(report.Findings, f => f.RuleId is "DM0001" or "DM0002" or "DM0013");
        Assert.Equal("DM0013", finding.RuleId);
        Assert.Matches(
            $@"^Thread {facts["thread"]!["managedThreadId"]!.GetValue<int>()} ended the process with signal 11 \(SIGSEGV, an access to memory it may not touch\), writing to address 0x0, a null pointer, in native code at .+, which {Regex.Escape(facts["caller"]!.GetValue<string>())} called through {Regex.Escape(facts["nativeMethod"]!.GetValue<string>())}\.$",
            finding.Message.Text);
        RuleRun unhandled = report.Rules.Single(r => r.RuleId == "DM0002");
        Assert.Equal(RuleOutcome.RuledOut, unhandled.Outcome);
        Assert.Contains("not with an exception that code threw", unhandled.Message, StringComparison.Ordinal);
    }

    // The runtime faulted in code that managed code calls without a transition, for which the stack walk lists a frame
    // without a method. That is no managed code, and the signal ended the process.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_crash_in_the_runtime_s_own_code_on_a_damaged_reference_is_found(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "damaged-reference")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        Finding finding = Assert.Single(report.Findings, f => f.RuleId == "DM0013");
        Assert.Equal(VerdictKind.Diagnosed, report.Verdict.Kind);
        int thread = corpusCase.Facts["thread"]!["managedThreadId"]!.GetValue<int>();
        Assert.Contains(AnalysisSubject.Thread(thread), finding.Subjects);
        if (corpusCase.Labels["dump"]!["os"]!.GetValue<string>() == "linux")
        {
            Assert.StartsWith(
                $"Thread {thread} ended the process with signal 11 (SIGSEGV, an access to memory it may not touch), reading address {corpusCase.Facts["faultAddress"]!.GetValue<string>()}, where no memory is mapped, in the .NET runtime's own code at libcoreclr.so",
                finding.Message.Text,
                StringComparison.Ordinal);
        }
    }

    // The memory that was called follows a page that may be run, whose protection the runtime's dump on Linux gives it. The
    // signal says that this one may not be run; a minidump holds the protection that Windows gave it.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_call_to_memory_that_may_not_be_run_is_not_said_to_be_allowed(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "data-run-as-code")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        JsonObject facts = corpusCase.Facts;
        string at = facts["faultAddress"]!.GetValue<string>();
        string caller = facts["caller"]!.GetValue<string>();
        bool linux = corpusCase.Labels["dump"]!["os"]!.GetValue<string>() == "linux";
        Finding finding = Assert.Single(report.Findings, f => f.RuleId == "DM0013");
        NativeFault fault = Assert.IsType<NativeFault>(Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<FatalErrorEvidence>()).Fault);
        FaultCall call = Assert.IsType<FaultCall>(fault.Call);
        Assert.StartsWith($"{caller}+0x", call.Location, StringComparison.Ordinal);
        Assert.Equal(
            $"Thread {facts["thread"]!["managedThreadId"]!.GetValue<int>()} ended the process with {(linux ? "signal 11 (SIGSEGV, an access to memory it may not touch)" : "exception 0xc0000005 (an access violation)")}, running code at address {at}, memory the dump shows holding data, not code, in the call at {call.Location}, called from {caller}.",
            finding.Message.Text);
        FaultAddress address = Assert.IsType<FaultAddress>(fault.Address);
        Assert.Equal((at, FaultAddressKind.NotExecutable, linux ? null : "rw-"), (address.Address, address.Kind, address.Protection));
        Assert.StartsWith($"Address {at} holds data, which may not be run as code:", fault.Explanation[1], StringComparison.Ordinal);
    }

    // No frame can be unwound at address 0 itself: only the return address on top of the stack leads to the call.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_call_through_a_null_function_pointer_is_shown_with_the_code_that_made_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "null-callback")
        {
            return;
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        AnalysisReport report = Analyze(corpusCase);

        JsonObject facts = corpusCase.Facts;
        int thread = facts["thread"]!["managedThreadId"]!.GetValue<int>();
        string caller = facts["caller"]!.GetValue<string>();
        string? native = facts["nativeMethod"]?.GetValue<string>();
        Finding finding = Assert.Single(report.Findings, f => f.RuleId == "DM0013");
        NativeFault fault = Assert.IsType<NativeFault>(Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<FatalErrorEvidence>()).Fault);
        FaultCall call = Assert.IsType<FaultCall>(fault.Call);
        Assert.StartsWith("call ", call.Text, StringComparison.Ordinal);
        Assert.Equal(("0x0", FaultAddressKind.NearNull), (fault.Address?.Address, fault.Address?.Kind));
        Assert.Equal(
            native is null
                ? $"Thread {thread} ended the process with exception 0xc0000005 (an access violation), running code at address 0x0, a null pointer, in the call at {call.Location}, called from {caller}."
                : $"Thread {thread} ended the process with signal 11 (SIGSEGV, an access to memory it may not touch), running code at address 0x0, a null pointer, in the call at {call.Location}, which {caller} called through {native}.",
            finding.Message.Text);

        // The stack goes on from address 0 to the function that made the call, and from there to the managed code.
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        ThreadFrame[] frames = [.. StackReport.Read(session, thread, new StackOptions { Top = 0 }, cancellationToken).Frames!.Items];
        int stopped = Array.FindIndex(frames, static f => f.InstructionPointer == "0x0");
        Assert.True(stopped >= 0, string.Join('\n', frames.Select(static f => f.Name)));
        Assert.Null(frames[stopped].UnwindNote);
        int called = Array.FindIndex(frames, f => f.Method?.Name == caller);
        ThreadFrame[] between = [.. frames[(stopped + 1)..called].Where(static f => f.Kind == FrameKind.Native)];
        if (native is not null)
        {
            Assert.NotEmpty(between);
            Assert.All(between, static f => Assert.StartsWith("libc.", f.Name, StringComparison.Ordinal));
            Assert.StartsWith("libc.", call.Location, StringComparison.Ordinal);
        }
    }

    // A finalizer in Thread.Sleep is blocked when its code passes the infinite timeout, read from the dump or, where a
    // heap dump lacks the module's image, as on Windows, from the same build of the module's file, which the finding
    // then cites; one that sleeps for a while is slow, not blocked.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_finalizer_is_blocked_when_its_code_sleeps_for_good_and_slow_when_it_sleeps_for_a_while(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario is not ("finalizer-asleep" or "slow-finalizer"))
        {
            return;
        }

        Assert.SkipWhen(corpusCase.Scenario == "slow-finalizer" && corpusCase.IsBetweenFinalizers(), $"{id} was written between two finalizers.");
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        AnalysisReport report = Analyze(corpusCase);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        ThreadActivity finalizer = Assert.Single(new ThreadStacks(session.Runtime!, dac: null, cancellationToken).Activities, static a => a.Thread.IsFinalizer);
        SleepCheck sleep = Assert.IsType<SleepCheck>(finalizer.CheckSleep(session));
        RuleRun run = report.Rules.Single(r => r.RuleId == "DM0005");
        if (corpusCase.Scenario == "slow-finalizer")
        {
            Assert.False(sleep.ForGood);
            Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
            Assert.EndsWith("which sleeps, not blocked: nowhere does its code pass Thread.Sleep the infinite timeout as a constant.", run.Message);
            return;
        }

        Assert.True(sleep.ForGood);
        Finding finding = Assert.Single(report.Findings, f => f.RuleId == "DM0005");
        Assert.Contains("waiting for a sleep with no timeout to end", finding.Message.Text, StringComparison.Ordinal);
        int cited = finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>().Count(static c => c.Name == "sleeps-read-outside-the-dump");
        Assert.Equal(sleep.FileSource is null ? 0 : 1, cited);
    }

    // The runtime shows neither wait: .NET waits for a socket with short sleeps, and native code runs as far as the
    // runtime knows. The library is read from the native frames, and on Linux the holder from the lock itself.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_finalizer_that_waits_inside_a_library_is_blocked_and_one_that_sleeps_there_is_not(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario is not ("finalizer-socket-close" or "finalizer-native-lock" or "finalizer-native-sleep" or "finalizer-short-call"))
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);
        RuleRun run = report.Rules.Single(r => r.RuleId == "DM0005");
        if (corpusCase.Scenario is "finalizer-native-sleep" or "finalizer-short-call")
        {
            bool read = corpusCase.Labels["dump"]!["os"]!.GetValue<string>() != "macos";
            Assert.Equal(read ? RuleOutcome.RuledOut : RuleOutcome.Inconclusive, run.Outcome);
            if (corpusCase.Scenario == "finalizer-short-call" && !read)
            {
                Assert.Contains("that the runtime's walk of the stack does not show", run.Message, StringComparison.Ordinal);
                return;
            }

            if (!corpusCase.IsBetweenFinalizers())
            {
                Assert.Contains(corpusCase.Facts["nativeMethod"]!.GetValue<string>(), run.Message, StringComparison.Ordinal);
            }

            return;
        }

        Finding finding = Assert.Single(report.Findings, f => f.RuleId == "DM0005");
        Assert.Equal(Confidence.High, finding.Confidence);
        if (corpusCase.Scenario == "finalizer-socket-close")
        {
            Assert.Contains("waiting for every call that uses the socket it closes to end", finding.Message.Text, StringComparison.Ordinal);
            LockTableEvidence held = Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<LockTableEvidence>());
            int receiver = corpusCase.Facts["receiver"]!["managedThreadId"]!.GetValue<int>();
            Assert.Equal(receiver, Assert.Single(Assert.Single(held.Locks).Waiters).ManagedThreadId);
            return;
        }

        string library = corpusCase.Facts["library"]!.GetValue<string>();
        string holder = corpusCase.Facts["holderInLock"]!.GetValue<bool>() ? $" held by thread {corpusCase.Facts["holder"]!["managedThreadId"]!.GetValue<int>()}" : "";
        // Windows can list a file whose name ends in .dll as .DLL.
        Assert.Contains($"waiting for a lock inside {library}{holder}, so", finding.Message.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(finding.Subjects, s => s.Kind == SubjectKind.Module && string.Equals(s.Id, library, StringComparison.OrdinalIgnoreCase));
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

    public static TheoryData<string> WrappedCrashes => [.. CorpusCase.IdsOf("static-constructor-crash"), .. CorpusCase.IdsOf("failed-tasks-crash")];

    /// <summary>The exception that ends the process only says that another one happened, so both rules go on to that one.</summary>
    [Theory]
    [MemberData(nameof(WrappedCrashes))]
    public void A_crash_on_an_exception_with_an_inner_one_names_what_happened_first(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        JsonNode cause = corpusCase.Facts["cause"]!;
        string type = cause["exceptionType"]!.GetValue<string>(), method = cause["throwingMethod"]!.GetValue<string>();

        AnalysisReport report = AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { RuleIds = new HashSet<string> { "DM0001", "DM0002" } }, TestContext.Current.CancellationToken);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

        foreach (string rule in new[] { "DM0001", "DM0002" })
        {
            Finding finding = Assert.Single(report.Findings, f => f.RuleId == rule);
            ExceptionDetail exception = Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ExceptionEvidence>()).Exception;
            ExceptionDetail inner = exception.InnerException!;
            // Registers and arguments are read on x64 only.
            string missing = corpusCase.Facts["field"] is null || corpusCase.Architecture != "x64" || LacksThrower(session, inner) ? "." : ": invoice.Payer was null.";
            string held = corpusCase.Facts["innerExceptions"] is { } count ? $"{count} exceptions, the first " : "";
            Assert.EndsWith($", caused by {held}{type} thrown in {method}{missing}", finding.Message.Text, StringComparison.Ordinal);
            Assert.Contains(AnalysisSubject.Type(type), finding.Subjects);
            Assert.Equal(corpusCase.Facts["innerExceptions"]?.GetValue<int>(), exception.InnerExceptionCount);
            Assert.Equal((type, null), (inner.Type, inner.InnerException));
            Assert.Contains(method, inner.KeptStack is { } kept ? [kept.ThrownIn!] : inner.Frames.Select(static f => f.Name));
        }
    }

    // Whether the dump lacks what the runtime keeps about the code that threw an exception. A dump of Windows holds that for the frames of
    // the runtime's own walk of the stacks, which has none of an inner exception, and for other code by chance.
    private static bool LacksThrower(DumpSession session, ExceptionDetail exception) =>
        OperatingSystem.IsWindows() && ExceptionStack.Frames(session.Runtime!.Heap.GetObject(Convert.ToUInt64(exception.Address, 16)).AsException()!).FirstOrDefault() is { } frame
        && session.Dac!.CodeHeaderAt(frame.InstructionPointer) is null;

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

        // Without a record the exception may still have been caught, so the sentence does not say that it ended the process,
        // and the doubt adds only what the sentence does not say. Of an exception that a catch block, or the thread pool for an
        // async void method, threw again, it does not say that no handler ran.
        bool again = corpusCase.Facts["rethrowingMethod"] is not null || corpusCase.Scenario == "async-void-crash";
        Assert.All(findings, finding =>
        {
            Assert.Equal(
                again ? "Thread {0} was stopped where it threw {1} again, first thrown in {2}, before another handler ran."
                    : corpusCase.Facts["cause"] is null ? "Thread {0} was stopped where it threw {1} in {2}, before any handler ran."
                    : "Thread {0} was stopped where it threw {1} in {2}, before any handler ran, caused by {3}.",
                finding.Message.Template);
            Assert.Equal("The dump does not record a crash, so a handler may still have caught the exception.", finding.Doubt);
        });
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_fatal_error_is_reported_with_what_ended_the_process_and_not_as_an_exception(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Problem != "fatal-error" || corpusCase.Scenario is "damaged-reference" or "native-crash-in-catch" or "data-run-as-code" or "null-callback")
        {
            return;
        }

        AnalysisReport report = AnalysisRunner.CreateDefault().Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { RuleIds = new HashSet<string> { "DM0001", "DM0002", "DM0013" } },
            TestContext.Current.CancellationToken);

        JsonObject facts = corpusCase.Facts;
        int thread = facts["thread"]!["managedThreadId"]!.GetValue<int>();
        bool linux = corpusCase.Labels["dump"]!["os"]!.GetValue<string>() == "linux";
        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("DM0013", finding.RuleId);
        Assert.Equal([finding.Id], report.Verdict.FindingIds);
        Assert.Contains(AnalysisSubject.Thread(thread), finding.Subjects);
        List<Evidence> cited = [.. finding.EvidenceIds.Select(e => report.Evidence[e])];
        FatalErrorEvidence fatal = Assert.Single(cited.OfType<FatalErrorEvidence>());
        Assert.Equal(thread, fatal.Thread?.ManagedThreadId);
        switch (corpusCase.Scenario)
        {
            case "stack-overflow":
                Assert.Equal(FatalErrorKind.StackOverflow, fatal.Error);
                if (linux)
                {
                    Assert.Equal([.. facts["recursion"]!.AsArray().Select(m => m!.GetValue<string>())], fatal.Recursion);
                    Assert.Matches(@"^Thread \d+ ended the process with a stack overflow: .+ called each other in a cycle until the stack ran out, at least [\d,]+ frames deep\.$", finding.Message.Text);
                }
                else if (fatal.Recursion.Count > 0)
                {
                    // Where the walk stops before the recursion, it is read from return addresses, and must still be the right one.
                    Assert.Equal([.. facts["recursion"]!.AsArray().Select(m => m!.GetValue<string>())], fatal.Recursion);
                }

                break;
            case "fail-fast" or "fail-fast-in-catch":
                Assert.Equal(FatalErrorKind.FailFast, fatal.Error);
                Assert.Equal(facts["caller"]!.GetValue<string>(), fatal.Caller?.Name);
                Assert.Equal(facts["message"]!.GetValue<string>(), fatal.Message);
                Assert.Contains(AnalysisSubject.Method(facts["caller"]!.GetValue<string>()), finding.Subjects);
                Assert.Contains(AnalysisSubject.Type(facts["innerExceptionType"]!.GetValue<string>()), finding.Subjects);
                Assert.Equal("Thread {0} ended the process: {1} called Environment.FailFast with the message \"{2}\" and the exception {3}.", finding.Message.Template);
                break;
            default:
                Assert.Equal(FatalErrorKind.NativeCrash, fatal.Error);
                Assert.Equal(facts["caller"]!.GetValue<string>(), fatal.Caller?.Name);
                Assert.Equal(facts["nativeMethod"]!.GetValue<string>(), fatal.NativeMethod?.Name);
                Assert.Contains(AnalysisSubject.Method(facts["caller"]!.GetValue<string>()), finding.Subjects);
                if (linux)
                {
                    // The kernel's signal information names the address memset wrote, and the signal frame where it faulted.
                    CrashEvidence signal = Assert.Single(cited.OfType<CrashEvidence>());
                    Assert.Equal((1, facts["faultAddress"]!.GetValue<string>()), (signal.SignalCode, signal.FaultAddress));
                    Assert.NotNull(fatal.FaultLocation);
                    NativeCodeLocation fault = fatal.FaultLocation;
                    Assert.Equal((facts["faultModule"]!.GetValue<string>(), false), (fault.Module, fault.InRuntime));
                    Assert.Null(fatal.DuringGarbageCollection);
                    Assert.Equal("Thread {0} ended the process with {1}, in {2}, which {3} called through {4}.", finding.Message.Template);
                    Assert.Equal(
                        $"Thread {thread} ended the process with signal 11 (SIGSEGV, an access to memory it may not touch), writing to address 0x0, a null pointer, in native code at {fault}, which {facts["caller"]!.GetValue<string>()} called through {facts["nativeMethod"]!.GetValue<string>()}.",
                        finding.Message.Text);
                }

                AssertFaultExplained(fatal, facts, linux);
                break;
        }

        // A Linux core records the signal of the thread; the dumps the runtime writes on Windows record no crash, but the
        // thread that crashed in native code holds the record Windows' exception dispatch saved on its stack.
        if (linux)
        {
            Assert.Equal(Confidence.High, finding.Confidence);
            Assert.Equal(facts["signal"]?.GetValue<int>() ?? 6, Assert.Single(cited.OfType<CrashEvidence>()).Signal);
        }
        else if (corpusCase.Scenario == "native-crash")
        {
            Assert.Equal(Confidence.High, finding.Confidence);
            CrashEvidence saved = Assert.Single(cited.OfType<CrashEvidence>());
            Assert.Equal(
                (facts["exceptionCode"]!.GetValue<string>(), facts["faultAddress"]!.GetValue<string>(), FaultAccess.Write, CrashRecordSource.ThreadStack),
                (saved.ExceptionCode, saved.FaultAddress, saved.FaultAccess, saved.RecordedIn));
            Assert.StartsWith($"Thread {thread} ended the process with exception 0xc0000005 (an access violation), writing to address 0x0, a null pointer, in native code at ", finding.Message.Text, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(Confidence.Medium, finding.Confidence);
            Assert.Empty(cited.OfType<CrashEvidence>());
        }

        RuleRun unhandled = report.Rules.Single(r => r.RuleId == "DM0002");
        Assert.Equal(RuleOutcome.RuledOut, unhandled.Outcome);
        Assert.Contains("not with an exception that code threw", unhandled.Message, StringComparison.Ordinal);
        Assert.Equal(RuleOutcome.RuledOut, report.Rules.Single(r => r.RuleId == "DM0001").Outcome);
    }

    // memset wrote at the null pointer that PixelBuffer.Clear passed on: the registers that the signal frame or the exception
    // dispatch saved show the instruction, the address and the managed argument that holds it.
    private static void AssertFaultExplained(FatalErrorEvidence fatal, JsonObject facts, bool linux)
    {
        NativeFault fault = Assert.IsType<NativeFault>(fatal.Fault);
        Assert.Equal(linux ? SavedContextSource.SignalFrame : SavedContextSource.ExceptionDispatch, fault.RegistersFrom);
        Assert.NotNull(fault.ContextAddress);
        FaultInstruction instruction = Assert.IsType<FaultInstruction>(fault.Instruction);
        Assert.Equal(fatal.FaultLocation?.Address, instruction.Address);
        FaultOperand faulted = Assert.Single(fault.Operands, o => o.Faulted);
        Assert.Equal((facts["faultAddress"]!.GetValue<string>(), OperandAccess.Write), (faulted.Address, faulted.Access));
        FaultAddress address = Assert.IsType<FaultAddress>(fault.Address);
        Assert.Equal((facts["faultAddress"]!.GetValue<string>(), FaultAddressKind.NearNull, FaultAddressSource.Record), (address.Address, address.Kind, address.From));
        Assert.Equal(17, fault.Registers.Count);
        Assert.Null(fault.Call);
        Assert.Contains("Address 0x0 is a null pointer", string.Join(" ", fault.Explanation), StringComparison.Ordinal);

        // The argument that holds the null pointer: the caller's, or that of the method that marshals it to memset. On
        // Windows .NET 10 the runtime's data access library fails to read the caller's variables, and the fault says so.
        string caller = facts["caller"]!.GetValue<string>();
        if (fault.PointerOrigin is not { } origin)
        {
            Assert.False(linux);
            string limit = Assert.Single(fault.Limits);
            Assert.StartsWith("No pointer argument or local in the ", limit, StringComparison.Ordinal);
            Assert.Contains($" holds 0x0 where its value was read, so where the pointer came from is not known. The arguments and locals of {caller} (frame ", limit, StringComparison.Ordinal);
            Assert.Contains("), the managed code nearest the fault, were not read: the runtime's data access library ", limit, StringComparison.Ordinal);
            return;
        }

        Assert.Equal(("0x0", true), (origin.Value, origin.IsArgument));
        Assert.Contains(origin.Method.Name, (string[])[caller, facts["nativeMethod"]!.GetValue<string>()]);
        Assert.Equal(faulted.Registers.Select(r => r.Name), [origin.Register]);
        Assert.Empty(fault.Limits);
    }

    // Only Linux dumps carry a crash record, so the path that Windows and macOS rely on is run on every OS.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Without_a_crash_record_the_runtimes_own_exception_finds_a_stack_overflow_and_a_fail_fast(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Problem != "fatal-error")
        {
            return;
        }

        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);
        var state = new AnalysisState(session.Summary, session.Runtime!, TestContext.Current.CancellationToken);

        IReadOnlyList<FatalError> found = FatalErrors.Find(CrashRecord.Unknown, state.Stacks, state.ExceptionOf, TestContext.Current.CancellationToken);

        int thread = corpusCase.Facts["thread"]!["managedThreadId"]!.GetValue<int>();
        switch (corpusCase.Scenario)
        {
            case "stack-overflow" or "fail-fast" or "fail-fast-in-catch":
                FatalError error = Assert.Single(found);
                Assert.Equal(corpusCase.Scenario == "stack-overflow" ? FatalErrorKind.StackOverflow : FatalErrorKind.FailFast, error.Kind);
                Assert.Equal(thread, error.Activity?.Thread.ManagedThreadId);
                Assert.False(error.Recorded);
                break;
            default:
                // The runtime makes no exception for a crash in native code on Linux, so only the record shows it there.
                if (corpusCase.Labels["dump"]!["os"]!.GetValue<string>() == "linux")
                {
                    Assert.Empty(found);
                }
                else
                {
                    Assert.Equal(FatalErrorKind.NativeCrash, Assert.Single(found).Kind);
                }

                break;
        }
    }

    // glibc records a message only when it aborts for a reason of its own, such as a double free it finds; no scenario
    // makes it abort, and Environment.FailFast's abort leaves none, so every dump must show none, which also shows that
    // the variable is found where the C library keeps it.
    [Theory]
    [MemberData(nameof(Cases))]
    public void The_C_library_records_no_abort_message_where_it_did_not_abort(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Labels["dump"]!["os"]!.GetValue<string>() != "linux")
        {
            return;
        }

        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);
        ModuleInfo? libc = session.Target.EnumerateModules().FirstOrDefault(m => Path.GetFileName(m.FileName) == "libc.so.6");
        if (libc is null)
        {
            // Another C library, such as musl, which records no message.
            return;
        }

        NativeModule? module = session.NativeModules.Find(libc.ImageBase);
        Assert.NotNull(module);
        ulong? variable = ExportTable.FindElfObject(module, "__abort_msg");
        Assert.NotNull(variable);
        Assert.InRange(variable.Value, module.Base, module.End - 8);
        Assert.Null(ExportTable.FindElfObject(module, "memset"));
        Assert.Null(new CrashSite(session, HeapState.Of(session.Summary)).AbortMessage());
    }

    // A Windows minidump's exception record can be written at the first chance to handle the exception, so a native crash
    // it names is reported as what the dump was written for, never as the end of the process. Linux cores record a
    // signal instead, so the record is given to the state here, on the thread that crashed.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_native_crash_that_an_exception_record_names_is_not_said_to_have_ended_the_process(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "native-crash")
        {
            return;
        }

        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);
        int threadId = corpusCase.Facts["thread"]!["managedThreadId"]!.GetValue<int>();
        ClrThread thread = Assert.Single(session.Runtime!.Threads, t => t.IsAlive && t.ManagedThreadId == threadId);
        var state = new AnalysisState(session.Summary, session.Runtime!, TestContext.Current.CancellationToken)
        {
            Crash = new CrashRecord(CrashRecordKind.Exception, thread.OSThreadId, 0xc0000005),
        };
        var rule = new FatalErrorRule();

        RuleResult result = rule.Evaluate(new RuleContext(state, rule.Descriptor), TestContext.Current.CancellationToken);

        Finding finding = Assert.Single(Assert.IsType<Detected>(result.Value).Findings);
        Assert.Equal("The dump was written for {1} on thread {0}, in {2}, which {3} called through {4}.", finding.Message.Template);
        Assert.Equal(
            $"The dump was written for exception 0xc0000005 (an access violation) on thread {threadId}, in native code, which {corpusCase.Facts["caller"]!.GetValue<string>()} called through {corpusCase.Facts["nativeMethod"]!.GetValue<string>()}.",
            finding.Message.Text);
        Assert.Equal(Confidence.Medium, finding.Confidence);
        Assert.Equal("A tool can write a dump when an exception is raised, before native code that handles it runs, so the process may have gone on.", finding.Doubt);
    }

    // The stack walk of a stack overflow can stop before the recursion, as it does on Windows, where the recursion is then
    // read from the return addresses on the stack alone: here the walk gets through, and both must show the same cycle.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Return_addresses_on_an_overflowed_stack_show_the_recursion_its_walk_shows(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "stack-overflow")
        {
            return;
        }

        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);
        var state = new AnalysisState(session.Summary, session.Runtime!, TestContext.Current.CancellationToken);
        int threadId = corpusCase.Facts["thread"]!["managedThreadId"]!.GetValue<int>();
        ClrThread thread = Assert.Single(session.Runtime!.Threads, t => t.IsAlive && t.ManagedThreadId == threadId);
        FatalError error = Assert.Single(state.FatalErrors);
        string[] recursion = [.. corpusCase.Facts["recursion"]!.AsArray().Select(m => m!.GetValue<string>())];

        (IReadOnlyList<string> methods, int returnAddresses) = Assert.NotNull(FatalErrors.ReadRecursion(thread, TestContext.Current.CancellationToken));

        Assert.Equal(recursion, methods);
        Assert.InRange(returnAddresses, FatalErrors.MinReadRepeats * recursion.Length, int.MaxValue);
        if (error.Evidence.RecursionSource == RecursionSource.StackWalk)
        {
            Assert.Equal(error.Evidence.Recursion, methods);
            Assert.Null(error.Evidence.ReturnAddresses);

            // Each call of the cycle pushed one return address; the walk shows the calls the stack holds, up to 4,096 frames.
            ThreadGroupEvidence walked = Assert.IsType<ThreadGroupEvidence>(state.Stacks.GroupOf(thread));
            Assert.True(walked.FrameCountIsLowerBound ? returnAddresses >= walked.FrameCount - ClrMapping.MaxFrames : returnAddresses <= walked.FrameCount, $"{returnAddresses} return addresses, {walked.FrameCount} frames walked");
        }
        else
        {
            // Only on Windows does the walk stop before the recursion.
            Assert.Equal("windows", corpusCase.Labels["dump"]!["os"]!.GetValue<string>());
            Assert.Equal((RecursionSource.ReturnAddresses, returnAddresses), (error.Evidence.RecursionSource, error.Evidence.ReturnAddresses));
            Assert.Equal(recursion, error.Evidence.Recursion);
        }

        // The finding says where the methods were read when the walk did not show them.
        var read = new AnalysisState(session.Summary, session.Runtime!, TestContext.Current.CancellationToken)
        {
            FatalErrors = [error with { Evidence = error.Evidence with { Recursion = methods, RecursionSource = RecursionSource.ReturnAddresses, ReturnAddresses = returnAddresses } }],
        };
        var rule = new FatalErrorRule();
        Finding finding = Assert.Single(Assert.IsType<Detected>(rule.Evaluate(new RuleContext(read, rule.Descriptor), TestContext.Current.CancellationToken).Value).Findings);
        Assert.Equal(
            $"Thread {threadId} ended the process with a stack overflow: {string.Join(" and ", recursion)} called each other in a cycle until the stack ran out. The stack walk stopped before the recursion, so the calls were read from {returnAddresses.ToString("N0", CultureInfo.InvariantCulture)} return addresses on the stack.",
            finding.Message.Text);
        Assert.All(recursion, method => Assert.Contains(AnalysisSubject.Method(method), finding.Subjects));
        Assert.Equal(error.Recorded ? Confidence.High : Confidence.Medium, finding.Confidence);
    }

    // Stack memory holds stale values, so return addresses must never show a recursion that the stack does not hold.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Return_addresses_show_a_recursion_only_where_the_walk_shows_its_methods(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        foreach (ClrThread thread in dump.Runtime.Threads.Where(t => t.IsAlive))
        {
            if (FatalErrors.ReadRecursion(thread, TestContext.Current.CancellationToken) is not var (methods, returnAddresses))
            {
                continue;
            }

            Assert.True(corpusCase.Scenario == "stack-overflow", $"Thread {thread.ManagedThreadId}: {returnAddresses} return addresses into {string.Join(", ", methods)}");
            HashSet<string> walked = [.. ThreadWalk.Frames(thread).Where(f => f.Method is not null).Select(f => ClrMapping.MethodName(f.Method!))];
            if (!methods.Any(walked.Contains))
            {
                // The walk stopped before the recursion, as it can on Windows, so it cannot vouch for the methods: the
                // thread must be the one that overflowed, and the methods its labelled recursion.
                Assert.Equal(corpusCase.Facts["thread"]!["managedThreadId"]!.GetValue<int>(), thread.ManagedThreadId);
                Assert.Equal([.. corpusCase.Facts["recursion"]!.AsArray().Select(m => m!.GetValue<string>())], methods);
                continue;
            }

            Assert.All(methods, method => Assert.Contains(method, walked));
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Starvation_is_found_or_ruled_out_on_counts_and_names_sync_over_async_as_its_cause(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (!BlocksPoolThreads(corpusCase))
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
            // On a machine with many processors the pool can have started a thread for each of them by then.
            bool allTaken = corpusCase.Facts["queuedWorkItems"]?.GetValue<int>() is { } items && run.Message!.Contains(string.Create(CultureInfo.InvariantCulture, $", blocked: {items},"), StringComparison.Ordinal);
            bool ruledOutOnThreads = run.Outcome == RuleOutcome.RuledOut && run.Message!.Contains("Queued work items: ", StringComparison.Ordinal)
                && (allTaken || !run.Message.StartsWith("No work item", StringComparison.Ordinal));
            Assert.True(ruledOutOnThreads, $"DM0007: {run.Outcome}: {run.Message}{Environment.NewLine}{DescribeThreads(corpusCase)}");
            return;
        }

        Assert.Contains(new CausalLink { From = blocking.Id, To = starvation.Id, Relation = CausalRelation.Causes }, report.Links);
        var queued = Assert.IsType<CounterEvidence>(report.Evidence[starvation.EvidenceIds[0]]);
        Assert.Equal("queued-work-items", queued.Name);

        // A scenario that queues work items of its own knows how many it queued; a web app's queues hold its requests'
        // work, which the app does not count.
        Assert.InRange(queued.Value, 1, corpusCase.Facts["queuedWorkItems"]?.GetValue<int>() ?? int.MaxValue);

        // A task wait tells the pool that its thread blocks, and the pool's log shows that it added threads for it.
        Assert.True(Counters(report, starvation).GetValueOrDefault("thread-pool-blocking-adjustments") >= 1, "The finding cites no thread the pool added for blocked tasks.");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Starvation_by_threads_that_sleep_or_wait_for_io_names_their_methods_and_cites_the_pools_settings(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Problem != "thread-pool-starvation")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        var facts = corpusCase.Facts;
        Finding starvation = Assert.Single(report.Findings, f => f.RuleId == "DM0007");
        Dictionary<string, double> counters = Counters(report, starvation);
        Assert.Equal(
            facts["blockingMethods"]!.AsArray().Select(static m => AnalysisSubject.Method(m!.GetValue<string>())).OrderBy(static s => s.Id, StringComparer.Ordinal),
            starvation.Subjects.OrderBy(static s => s.Id, StringComparer.Ordinal));
        Assert.InRange(counters["queued-work-items"], 1, facts["queuedWorkItems"]!.GetValue<int>());
        Assert.Equal(facts["minimumThreads"]!.GetValue<int>(), counters["thread-pool-minimum-threads"]);
        Assert.True(counters["thread-pool-maximum-threads"] >= counters["thread-pool-minimum-threads"]);
        Assert.InRange(counters["thread-pool-cpu-utilization"], 0, 100);
        if (facts["runningMethod"] is null)
        {
            // Every thread holds its own: sleeping or reading does not tell the pool, so each thread past its minimum
            // is one it added because work starved.
            Assert.Equal(Confidence.High, starvation.Confidence);
            Assert.Null(starvation.Doubt);
            Assert.InRange(counters["thread-pool-threads"], facts["minimumBlockedThreads"]!.GetValue<int>(), double.MaxValue);
            Assert.False(counters.ContainsKey("running-thread-pool-threads"));
            Assert.True(
                counters.GetValueOrDefault("thread-pool-starvation-adjustments") >= counters["thread-pool-threads"] - counters["thread-pool-minimum-threads"],
                $"{starvation.Message.Text} Starvation adjustments: {counters.GetValueOrDefault("thread-pool-starvation-adjustments")}.");
            Assert.False(counters.ContainsKey("thread-pool-blocking-adjustments"));
        }
        else
        {
            // Fewer threads block than run code: the finding counts both, with less confidence, which the starvation the
            // pool logged raises.
            int blocked = facts["blockedThreads"]!.GetValue<int>();
            Assert.Equal(counters.GetValueOrDefault("thread-pool-starvation-adjustments") > 0 ? Confidence.Medium : Confidence.Low, starvation.Confidence);
            Assert.NotNull(starvation.Doubt);
            Assert.InRange(counters["running-thread-pool-threads"], Math.Max(blocked + 1, facts["minimumRunningThreads"]!.GetValue<int>()), double.MaxValue);
            Assert.Equal(blocked + counters["running-thread-pool-threads"], counters["thread-pool-threads"]);
            Assert.StartsWith(
                string.Create(CultureInfo.InvariantCulture, $"The thread pool is starved: {blocked} of its {counters["thread-pool-threads"]} threads are blocked and {counters["running-thread-pool-threads"]} run code, none is idle"),
                starvation.Message.Text,
                StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Pool_threads_that_sleep_or_wait_for_io_count_as_blocked_but_idle_threads_and_an_empty_queue_rule_starvation_out(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (!corpusCase.Parsed.Scenario.TrapFor.Contains("thread-pool-starvation"))
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        RuleRun run = report.Rules.Single(r => r.RuleId == "DM0007");
        // The consumers each hold a pool thread, and one more thread waits for them; the web app's trap awaits its calls
        // and holds none.
        int held = corpusCase.Facts["consumers"] is { } consumers ? consumers.GetValue<int>() + 1 : 0;
        Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
        Assert.Matches(
            string.Create(CultureInfo.InvariantCulture, $@"^No work item waits in the thread pool's queues\. Queued work items: 0; thread-pool threads: \d+, blocked: {held}, running: 0, idle: [1-9]\d*\.$"),
            run.Message);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_UI_thread_blocked_on_a_task_is_a_deadlock_only_when_its_own_queue_holds_what_the_task_needs(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        AnalysisReport report = Analyze(corpusCase);

        List<Finding> onThreads = [.. report.Findings.Where(f => f.RuleId == "DM0006" && f.Subjects.Any(s => s.Kind == SubjectKind.Thread))];
        if (corpusCase.Facts["uiThread"] is not { } uiThread)
        {
            Assert.Empty(onThreads);
            return;
        }

        using OpenDump dump = corpusCase.Open();
        int threadId = uiThread["managedThreadId"]!.GetValue<int>();
        Finding finding = Assert.Single(onThreads, f => f.Subjects.Contains(AnalysisSubject.Thread(threadId)));
        ObjectPathEvidence[] chains = [.. finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ObjectPathEvidence>()];
        string stack = $"{finding.Message.Text} Stack: {string.Join(" < ", OpenDump.Frames(dump.Thread(threadId)).Take(16))}";
        switch (corpusCase.Facts["deadlockCheck"]!.GetValue<string>())
        {
            case "deadlock":
                Assert.True(finding.Severity == Severity.Critical, stack);
                Assert.Empty(finding.NotChecked);
                break;

            case "not-queued":
                // The queue holds callbacks that refer to the task without completing it: the search must run and
                // reject them, not give up.
                Assert.True(finding.Severity == Severity.High, stack);
                Assert.Empty(chains);
                Assert.DoesNotContain("was not checked", finding.Message.Text, StringComparison.Ordinal);
                Assert.EndsWith("The dump shows no deadlock: nothing queued to the thread leads to the task.", finding.Message.Text, StringComparison.Ordinal);
                Assert.Empty(finding.NotChecked);
                return;

            case "can-end-otherwise":
                // The continuation is queued, but a timeout ends the wait without it.
                Assert.True(finding.Severity == Severity.High, stack);
                Assert.Empty(chains);
                Assert.Contains("can also complete through another task, a timeout or a cancellation", finding.Message.Text, StringComparison.Ordinal);
                Assert.Empty(finding.NotChecked);
                return;

            case var reasonCode:
                // The rule cannot tell, for the reason the case names: the finding must say so, not claim the thread
                // only hangs.
                Assert.True(finding.Severity == Severity.High, stack);
                Assert.Empty(chains);
                Assert.Contains("was not checked", finding.Message.Text, StringComparison.Ordinal);
                NotCheckedReason reason = JsonSerializer.Deserialize<NotCheckedReason>($"\"{reasonCode}\"");
                Assert.Equal([new NotCheckedProblem { Problem = "deadlock", ReasonCode = reason }], finding.NotChecked);
                return;
        }

        // The chain runs from the UI thread's Thread object, through its synchronization context and the queued
        // continuation of the awaiting method, to the task that method completes, which the UI thread waits for.
        ObjectPathEvidence chain = Assert.Single(chains);
        Assert.Equal("System.Threading.Thread", chain.Steps[0].Type);
        Assert.Equal(threadId, dump.Heap.GetObject(Address(chain.Steps[0])).ReadField<int>(dump.RuntimeMajorVersion >= 5 ? "_managedThreadId" : "m_ManagedThreadId"));
        Assert.Contains(chain.Steps, s => s.Type == corpusCase.Facts["synchronizationContext"]!.GetValue<string>());
        string awaitingMethod = corpusCase.Facts["awaitingMethod"]!.GetValue<string>();
        if (corpusCase.RuntimeAsync)
        {
            // Runtime async queues the task of the call itself, which leads to the methods suspended in it.
            var calls = new RuntimeAsyncCalls(dump.Runtime, session: null);
            Assert.Contains(chain.Steps, s => calls.Of(dump.Heap.GetObject(Address(s)))?.Methods.Any(m => m.Name == awaitingMethod) == true);
        }
        else
        {
            var (type, method) = OpenDump.SplitMember(awaitingMethod);
            Assert.Contains(chain.Steps, s => s.Type.Contains($"{type}+<{method}>d__", StringComparison.Ordinal));
        }

        for (int i = 1; i < chain.Steps.Count; i++)
        {
            Assert.True(RefersTo(dump.Heap.GetObject(Address(chain.Steps[i - 1])), chain.Steps[i].Field, Address(chain.Steps[i])), $"Step {i} of {chain.Title}");
        }

        ClrObject task = dump.Heap.GetObject(Address(chain.Steps[^1]));
        Assert.Equal(0, task.ReadField<int>("m_stateFlags") & 0x1600000);
        Assert.Equal(corpusCase.Facts["waiterType"]!.GetValue<string>(), task.ReadObjectField("m_continuationObject").Type?.DisplayName);
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void Without_the_heap_a_blocked_UI_thread_is_reported_without_a_claim_of_deadlock(string id)
    {
        var (corpusCase, variant) = CorpusCase.LoadVariant(id);
        if (corpusCase.Facts["uiThread"] is not { } uiThread)
        {
            return;
        }

        AnalysisReport report = AnalysisRunner.CreateDefault().Analyze(variant.Path, new AnalysisOptions { RuleIds = ThreadRules }, TestContext.Current.CancellationToken);

        Finding finding = Assert.Single(report.Findings, f => f.RuleId == "DM0006" && f.Subjects.Contains(AnalysisSubject.Thread(uiThread["managedThreadId"]!.GetValue<int>())));
        Assert.Equal(Severity.High, finding.Severity);
        Assert.DoesNotContain(finding.EvidenceIds, e => report.Evidence[e] is ObjectPathEvidence);
        Assert.Contains("was not checked, because the dump", finding.Message.Text, StringComparison.Ordinal);
        Assert.Equal([new NotCheckedProblem { Problem = "deadlock", ReasonCode = NotCheckedReason.HeapNotInDump }], finding.NotChecked);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_UI_thread_whose_Thread_object_is_not_found_is_reported_without_checking_for_a_deadlock(string id) =>
        // Without the handles that lead to the Thread objects, as when a runtime lays them out differently, the search
        // cannot start from the thread's synchronization context.
        AssertNotCheckedWith(id, runtime => new SynchronizationContexts(runtime, [], SynchronizationContexts.Waiters, TestContext.Current.CancellationToken),
            NotCheckedReason.SynchronizationContextNotFound, "its synchronization context was not found");

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_UI_thread_whose_waiter_is_not_found_is_reported_without_checking_for_a_deadlock(string id)
    {
        // Without the waiter types, the stack shows the task without its waiter, as while Task.Wait still spins before
        // it registers one. A thread without a synchronization context is not checked before the search gets that far.
        if (CorpusCase.Load(id).Facts["deadlockCheck"]?.GetValue<string>() == "no-synchronization-context")
        {
            return;
        }

        AssertNotCheckedWith(id, runtime => new SynchronizationContexts(runtime, runtime.EnumerateHandles(), FrozenSet<string>.Empty, TestContext.Current.CancellationToken),
            NotCheckedReason.WaiterNotOnStack, "its stack does not show the waiter that the wait registers on the task");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_that_the_program_started_are_reported_once_when_a_method_blocks_them_on_its_async_form(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["ownThreads"] is not { } ownThreads)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        Finding finding = Assert.Single(report.Findings, static f => f.RuleId == "DM0006");
        string method = corpusCase.Facts["blockingMethod"]!.GetValue<string>();
        Assert.Equal((FindingRole.Cause, Severity.Medium, Confidence.Medium), (finding.Role, finding.Severity, finding.Confidence));
        string asyncForm = corpusCase.Facts["asyncForm"]!.GetValue<string>();
        Assert.Equal($"{method} blocks until {asyncForm} completes instead of awaiting it, on {ownThreads.AsArray().Count} threads that the program started.", finding.Message.Text);
        Assert.Equal([AnalysisSubject.Method(method), AnalysisSubject.Method(asyncForm)], finding.Subjects);
        Assert.Equal(
            ownThreads.AsArray().Select(static t => t!.GetValue<int>()).Order(),
            finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ThreadGroupEvidence>().SelectMany(static g => g.Threads).Select(static t => t.ManagedThreadId).Order());
    }

    // The stacks show that the threads block on a task, but only the heap shows what the task is.
    [Theory]
    [MemberData(nameof(Variants))]
    public void Without_the_heap_threads_that_the_program_started_are_not_ruled_out(string id)
    {
        var (corpusCase, variant) = CorpusCase.LoadVariant(id);
        (string Method, int Threads)? blocked = corpusCase.Facts switch
        {
            { } f when f["ownThreads"] is { } own => (f["blockingMethod"]!.GetValue<string>(), own.AsArray().Count),
            { } f when f["waitingMethods"] is { } waiting => waiting.AsObject().Select(static m => (m.Key, m.Value!.AsArray().Count)).MaxBy(static m => m.Count),
            _ => null,
        };
        if (blocked is not { } expected)
        {
            return;
        }

        AnalysisReport report = AnalysisRunner.CreateDefault().Analyze(variant.Path, new AnalysisOptions { RuleIds = ThreadRules }, TestContext.Current.CancellationToken);

        RuleRun run = Assert.Single(report.Rules, static r => r.RuleId == "DM0006");
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump), (run.Outcome, run.ReasonCode));
        Assert.StartsWith(
            $"{expected.Threads} threads that the program started block on a task in {expected.Method}. Whether they wait for the async form of that method was not checked, because ",
            run.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_blocked_on_a_task_refers_to_the_task_and_its_waiter_from_its_stack(string id)
    {
        // The deadlock search starts from these tasks; on every runtime and OS the stack must show them once the wait
        // has begun. Task.Wait spins first, before it registers its waiter. ToBlockingEnumerable, which blocks the pool's
        // threads in one scenario, registers none.
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Problem != "sync-over-async" || corpusCase.Facts["poolBlocking"] is not null)
        {
            return;
        }

        using OpenDump dump = corpusCase.Open();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var stacks = new ThreadStacks(dump.Runtime, dac: null, cancellationToken);
        var contexts = new SynchronizationContexts(dump.Runtime, cancellationToken);
        string blockingMethod = corpusCase.Facts["blockingMethod"]!.GetValue<string>();
        List<ThreadActivity> blocked =
        [
            .. stacks.Activities.Where(a => a is { WaitsForTask: true, Blocking: Blocking.Wait, Caller: { } caller } && ClrMapping.MethodName(caller) == blockingMethod),
        ];

        Assert.NotEmpty(blocked);
        Assert.All(blocked, activity => Assert.NotEmpty(contexts.WaitedTasks(activity) ?? []));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Starvation_is_inconclusive_when_a_heap_walk_can_miss_objects(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (!BlocksPoolThreads(corpusCase) && corpusCase.Problem != "thread-pool-starvation")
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

    // The corpus has .NET Framework dumps on Windows only: a .NET dump read as .NET Framework takes the same path.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Starvation_is_not_ruled_out_where_the_check_does_not_read_the_pool_s_queues(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (!BlocksPoolThreads(corpusCase) || corpusCase.IsNetFramework)
        {
            return;
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: cancellationToken);
        DumpSummary framework = session.Summary with { Runtimes = [.. session.Summary.Runtimes.Select(r => r with { Kind = RuntimeKind.Framework })] };
        var rule = new ThreadPoolStarvationRule();
        using var state = new AnalysisState(framework, session.Runtime!, cancellationToken);

        RuleResult result = rule.Evaluate(new RuleContext(state, rule.Descriptor), cancellationToken);

        Inconclusive inconclusive = Assert.IsType<Inconclusive>(result.Value);
        Assert.Equal(
            (OutcomeReason.RuntimeNotSupported, "The thread pool's queues are not in the fields this check reads, as with .NET Framework, so thread-pool starvation is not ruled out."),
            (inconclusive.Code, inconclusive.Reason));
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

        // A fatal error ends the process without dispatching an exception, so nothing is marked.
        bool crash = corpusCase.Labels["dump"]!["trigger"]!.GetValue<string>() == "crash" && corpusCase.Problem != "fatal-error";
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
        // owned lock the roots name, and never a lock they do not. Where the calling frame still holds another one, as of an
        // earlier round of a loop, it says nothing.
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var stacks = new ThreadStacks(dump.Runtime, dac: null, cancellationToken);
        var rooted = new LockTable(dump.Runtime, dac: null, stacks.Activities, cancellationToken);
        var rootless = new LockTable(dump.Runtime, dac: null, stacks.Activities, static _ => [], cancellationToken);

        int recovered = 0;
        foreach (ThreadActivity activity in stacks.Activities.Where(a => a.Blocking == Blocking.Lock))
        {
            string? fromRoots = rooted.LockInStackRoots(activity);
            string? fromMemory = rootless.WaitedBy(activity.Thread)?.LockObject.Address;
            if (fromMemory is not null)
            {
                Assert.Equal(fromRoots, fromMemory);
            }

            if (fromRoots is not null && rooted.WaitedBy(activity.Thread) is { Owner: not null } waited && waited.LockObject.Address == fromRoots
                && (fromMemory is not null || LocksOnStack(dump, activity).Where(l => l.At >= activity.Frames[activity.CallerIndex].StackPointer).DistinctBy(static l => l.Lock).Count() < 2))
            {
                Assert.True(fromRoots == fromMemory, $"The roots name {fromRoots}, the stack memory {fromMemory ?? "nothing"}. {StackLocks(dump, activity)}");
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
        CorpusCase[] cases = [.. CorpusCase.Ids().Select(row => CorpusCase.Load(row.Data)).Where(c => c.Facts.ContainsKey("lockType"))];
        int leftOut = cases.Sum(LeaveOutThreadsWithLocklessCallerRoots);

        Assert.SkipWhen(leftOut == 0 && !CorpusFolder.IsWhole, "No case in this part of the corpus has one.");
        Assert.SkipWhen(leftOut == 0 && Array.Exists(cases, LacksCallerRoots), "The dumps lack the GC information of calling frames, which the runtime reads a frame's roots from.");
        Assert.NotEqual(0, leftOut);
    }

    private static bool LacksCallerRoots(CorpusCase corpusCase)
    {
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        var stacks = new ThreadStacks(session.Runtime!, session.Dac, TestContext.Current.CancellationToken);
        return stacks.Activities.Where(static a => a.Blocking == Blocking.Lock && a.CallerIndex >= 0)
            .Any(a => GcInfoHeader.Of(session, session.Runtime!, a.Frames[a.CallerIndex].InstructionPointer) is { Reading.Missing: true });
    }

    /// <summary>
    /// Keeps only the calling frame's stack roots that are not locks: the stack memory stands in only for a calling frame
    /// without roots, so each such thread must be left out instead of guessed from stack memory. Returns how many were.
    /// </summary>
    private static int LeaveOutThreadsWithLocklessCallerRoots(CorpusCase corpusCase)
    {
        using OpenDump dump = corpusCase.Open();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var stacks = new ThreadStacks(dump.Runtime, dac: null, cancellationToken);
        HashSet<ulong> heldMonitors = [.. dump.Runtime.Heap.EnumerateSyncBlocks().Where(s => s.IsMonitorHeld).Select(s => s.Object)];
        Dictionary<ulong, ulong> callerStackPointers = stacks.Activities
            .Where(a => a.Blocking == Blocking.Lock && a.CallerIndex >= 0)
            .ToDictionary(a => a.Thread.Address, a => a.Frames[a.CallerIndex].StackPointer);
        var lockless = new LockTable(dump.Runtime, dac: null, stacks.Activities, LocklessCallerRoots, cancellationToken);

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
            root.Object.Type?.DisplayName != "System.Threading.Lock" && !heldMonitors.Contains(root.Object.Address));
    }

    /// <summary>
    /// Runs DM0006 on a UI case with synchronization contexts that read less of the dump, and asserts that the UI
    /// thread's finding says the deadlock was not checked, for <paramref name="reason"/>.
    /// </summary>
    private static void AssertNotCheckedWith(string id, Func<ClrRuntime, SynchronizationContexts> contexts, NotCheckedReason reason, string because)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["uiThread"] is not { } uiThread)
        {
            return;
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: cancellationToken);
        ClrRuntime runtime = session.Runtime!;
        var state = new AnalysisState(session.Summary, runtime, () => contexts(runtime), cancellationToken);
        var rule = new SyncOverAsyncRule();

        RuleResult result = rule.Evaluate(new RuleContext(state, rule.Descriptor), cancellationToken);

        int threadId = uiThread["managedThreadId"]!.GetValue<int>();
        Finding finding = Assert.Single(Assert.IsType<Detected>(result.Value).Findings, f => f.Subjects.Contains(AnalysisSubject.Thread(threadId)));
        Assert.Equal(Severity.High, finding.Severity);
        Assert.Contains($"was not checked, because {because}", finding.Message.Text, StringComparison.Ordinal);
        Assert.Equal([new NotCheckedProblem { Problem = "deadlock", ReasonCode = reason }], finding.NotChecked);
    }

    /// <summary>The state and innermost frames of the threads the rules look at, so that a failure on CI shows what the dump holds.</summary>
    private static string DescribeThreads(CorpusCase corpusCase)
    {
        const ClrThreadState PoolThread = ClrThreadState.TS_TPWorkerThread | ClrThreadState.TS_CompletionPortThread;
        using OpenDump dump = corpusCase.Open();
        return string.Join(Environment.NewLine, dump.Runtime.Threads
            .Where(t => t.IsAlive && (t.CurrentException is not null || t.IsFinalizer || (t.State & PoolThread) != 0))
            .Select(t => $"  thread {t.ManagedThreadId} [{t.State}]{(t.CurrentException is { } e ? $" throwing {e.Type?.DisplayName}" : "")}: "
                + string.Join(" < ", ThreadWalk.Frames(t).Take(10).Select(Describe))));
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
            var frames = ThreadWalk.Frames(thread).Take(40).ToList();
            if (!frames.Exists(f => f.Method?.Type.DisplayName is "System.Threading.Lock" or "System.Threading.Monitor"))
            {
                continue;
            }

            lines.Add($"  thread {thread.ManagedThreadId} (OS {thread.OSThreadId}, {thread.State}):");
            lines.AddRange(frames.Select((f, i) => $"    #{i} sp={f.StackPointer:x} {Describe(f)}"));
            foreach (ClrStackRoot root in thread.EnumerateStackRoots())
            {
                ClrObject obj = root.Object;
                string owner = obj.Type?.DisplayName == "System.Threading.Lock" && obj.Type.GetFieldByName("_owningThreadId") is { } field
                    ? $" _owningThreadId={(field.ElementType == ClrElementType.UInt64 ? field.Read<ulong>(obj.Address, interior: false) : field.Read<uint>(obj.Address, interior: false))} ({field.ElementType})"
                    : "";
                lines.Add($"    root sp={root.StackFrame?.StackPointer:x} {root.StackFrame?.Method?.Name} -> {obj.Type?.DisplayName} {obj.Address:x}{owner}");
            }
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string Describe(ClrStackFrame frame) =>
        frame.Method is { } method ? $"{method.Type.DisplayName}.{method.Name}" : $"[{frame.FrameName ?? frame.Kind.ToString()}]";

    /// <summary>
    /// Whether <paramref name="from"/> refers to the object at <paramref name="to"/> through <paramref name="field"/>, a
    /// field path such as <c>&lt;&gt;t__builder.m_task</c>; through an element when <paramref name="field"/> is null.
    /// </summary>
    private static bool RefersTo(ClrObject from, string? field, ulong to)
    {
        if (field is null)
        {
            ClrArray array = from.AsArray();
            return Enumerable.Range(0, array.Length).Any(i => array.GetObjectValue(i).Address == to);
        }

        string[] path = field.Split('.');
        if (path.Length == 1)
        {
            return from.ReadObjectField(field).Address == to;
        }

        ClrValueType value = from.ReadValueTypeField(path[0]);
        foreach (string inner in path[1..^1])
        {
            value = value.ReadValueTypeField(inner);
        }

        return value.ReadObjectField(path[^1]).Address == to;
    }

    private static ulong Address(PathStep step) => ulong.Parse(step.Address.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>The frames from the blocking call to the frame after the caller, and where the stack refers to an object of type Lock.</summary>
    private static string StackLocks(OpenDump dump, ThreadActivity activity)
    {
        IEnumerable<string> frames = activity.Frames.Take(activity.CallerIndex + 2).Select(f => $"{f.StackPointer:x} {Describe(f)}");
        IEnumerable<string> locks = LocksOnStack(dump, activity).Select(static l => $"{l.At:x}={l.Lock:x}");
        return $"Frames: {string.Join(" < ", frames)}. Lock references: {string.Join(", ", locks)}.";
    }

    /// <summary>Where the stack refers to a <c>Lock</c>, from the blocking call to the end of the calling frame.</summary>
    private static (ulong At, ulong Lock)[] LocksOnStack(OpenDump dump, ThreadActivity activity) =>
        activity.ReadCallStack(dump.Runtime.DataTarget.DataReader, (stack, start) =>
        {
            int size = dump.Runtime.DataTarget.DataReader.PointerSize;
            List<(ulong, ulong)> found = [];
            for (int offset = 0; offset + size <= stack.Length; offset += size)
            {
                ulong value = ThreadActivity.Word(stack[offset..], size);
                if (dump.Heap.GetObject(value) is { IsValid: true, Type.DisplayName: "System.Threading.Lock" })
                {
                    found.Add((start + (ulong)offset, value));
                }
            }

            return found.ToArray();
        }) ?? [];

    /// <summary>Whether the case blocks thread-pool threads on tasks, as opposed to a UI thread or threads the program started.</summary>
    private static bool BlocksPoolThreads(CorpusCase corpusCase) =>
        corpusCase.Problem == "sync-over-async" && corpusCase.Facts["uiThread"] is null && corpusCase.Facts["ownThreads"] is null && corpusCase.Facts["poolBlocking"] is null;

    /// <summary>The counters a finding cites, by name.</summary>
    private static Dictionary<string, double> Counters(AnalysisReport report, Finding finding) =>
        finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>().ToDictionary(static c => c.Name, static c => c.Value);

    private static AnalysisReport Analyze(CorpusCase corpusCase) =>
        AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { RuleIds = ThreadRules }, TestContext.Current.CancellationToken);

    /// <summary>A dump whose memory holds zeros in one place.</summary>
    private sealed class WithZeroAt(IDataReader dump, ulong start, int length) : IDataReader
    {
        public string DisplayName => dump.DisplayName;

        public bool IsThreadSafe => dump.IsThreadSafe;

        public OSPlatform TargetPlatform => dump.TargetPlatform;

        public Architecture Architecture => dump.Architecture;

        public int ProcessId => dump.ProcessId;

        public int PointerSize => dump.PointerSize;

        public IEnumerable<ModuleInfo> EnumerateModules() => dump.EnumerateModules();

        public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context) => dump.GetThreadContext(threadID, contextFlags, context);

        public void FlushCachedData() => dump.FlushCachedData();

        public int Read(ulong address, Span<byte> buffer)
        {
            int read = dump.Read(address, buffer);
            for (int i = 0; i < length; i++)
            {
                if (start + (ulong)i - address is var at && at < (ulong)read)
                {
                    buffer[(int)at] = 0;
                }
            }

            return read;
        }

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged
        {
            value = default;
            Span<byte> bytes = MemoryMarshal.AsBytes(new Span<T>(ref value));
            return Read(address, bytes) == bytes.Length;
        }

        public T Read<T>(ulong address)
            where T : unmanaged => Read(address, out T value) ? value : default;

        public bool ReadPointer(ulong address, out ulong value)
        {
            Span<byte> bytes = stackalloc byte[sizeof(ulong)];
            bool read = Read(address, bytes[..PointerSize]) == PointerSize;
            value = MemoryMarshal.Read<ulong>(bytes);
            return read;
        }

        public ulong ReadPointer(ulong address) => ReadPointer(address, out ulong value) ? value : 0;
    }
}
