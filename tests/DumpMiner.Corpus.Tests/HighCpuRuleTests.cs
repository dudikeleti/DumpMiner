// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Native;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>DM0011 on the corpus: threads that spin in one method, regular expressions without a timeout, and work that ends.</summary>
public sealed class HighCpuRuleTests
{
    private const string NeedsTwo = "One dump cannot tell work that ends from a loop that does not, so a finding needs 2 threads in one method, or ";

    private const string NoTimes = "the CPU time of a thread that runs alone, which the dump does not record";

    private const string NoStart = "when a thread that runs alone started, which the dump does not record";

    private const string NoneLong = "a thread alone that spent 90% or more of at least 10 seconds of life on a processor, which none did";

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public static TheoryData<string> Variants => CorpusCase.VariantIds();

    public static TheoryData<string> ClockCases => [.. CorpusCase.IdsOf("clock-polling")];

    public static TheoryData<string> WorkCases => [.. CorpusCase.IdsOf("report-in-progress")];

    [Theory]
    [MemberData(nameof(Cases))]
    public void High_cpu_rule_reports_only_labelled_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        AnalysisReport report = Analyze(corpusCase.DumpPath, corpusCase);

        RuleRun run = Assert.Single(report.Rules);
        if (CorpusCase.NeedsNativeFrames(run))
        {
            return;
        }

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => f.Problem == run.Problem).ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsMatchedBy(finding)));
        Assert.All(corpusCase.Expected.Where(f => f.Problem == run.Problem), label => Assert.Contains(report.Findings, label.IsMatchedBy));
        Assert.Equal(run.FindingIds.Count > 0 ? RuleOutcome.Found : RuleOutcome.RuledOut, run.Outcome);
        if (run.Outcome == RuleOutcome.RuledOut)
        {
            // Only a Windows minidump records the threads' CPU times, and with them when each thread started.
            string or = Times(corpusCase.DumpPath).Count == 0 ? Regex.Escape(NoTimes) : $"({Regex.Escape(NoStart)}|{Regex.Escape(NoneLong)})";
            Assert.Matches(
                $@"^(No thread runs code of the program and waits for nothing\.|No thread is seen to run .* one thread alone is no finding\.|(Only thread \d+ in \S+ runs|\d+ threads run) code of the program and wait(s)? for nothing.*\. {Regex.Escape(NeedsTwo)}{or}\.)$",
                run.Message);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_that_spin_in_one_method_are_counted_and_their_stack_shown(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario is not ("hot-loop" or "clock-polling" or "busy-wait"))
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase.DumpPath, corpusCase);

        string method = corpusCase.Facts["hotMethod"]!.GetValue<string>();
        int[] threads = [.. corpusCase.Facts["hotThreads"]!.AsArray().Select(static t => t!.GetValue<int>()).Order()];
        Finding finding = Assert.Single(report.Findings);
        Assert.Equal([Subject.Method(method)], finding.Subjects);
        Assert.Equal("{0} run {1} and wait for nothing.", finding.Message.Template);
        Assert.Equal([$"{threads.Length} threads", method], finding.Message.Arguments.Select(static a => a.Text));
        Assert.StartsWith("One dump shows one moment", finding.Doubt, StringComparison.Ordinal);

        // Dedicated threads: the finding cites no thread pool, and CPU time only where the dump records it.
        Evidence[] evidence = [.. finding.EvidenceIds.Select(e => report.Evidence[e])];
        ThreadGroupEvidence[] stacks = [.. evidence.OfType<ThreadGroupEvidence>()];
        ThreadRef[] shown = [.. stacks.SelectMany(static s => s.Threads)];
        Assert.Same(stacks[0], report.Evidence[finding.Message.Arguments[1].EvidenceId!]);
        Assert.Equal(threads, shown.Select(static t => t.ManagedThreadId).Order());
        Assert.All(stacks, s => Assert.Equal(method, corpusCase.Scenario == "hot-loop" ? s.Frames[0].Name : s.Frames.First(static f => f.Name.StartsWith("DumpMiner", StringComparison.Ordinal)).Name));

        // Only what the loop calls differs between the stacks of the threads that wait for an order.
        Assert.True(corpusCase.Scenario == "busy-wait" || stacks.Length == 1);
        CounterEvidence count = Assert.IsType<CounterEvidence>(evidence[0]);
        Assert.Equal(("running-threads", (double)threads.Length), (count.Name, count.Value));
        Assert.Same(count, report.Evidence[finding.Message.Arguments[0].EvidenceId!]);
        var (counters, confidence) = Cpu(report, Times(corpusCase.DumpPath), shown);
        Assert.Equal(OperatingSystem.IsWindows(), counters.Count > 0);
        Assert.Equal(counters, evidence.OfType<CounterEvidence>().Skip(1).Select(static c => (c.Name, c.Value)));
        Assert.Equal((FindingRole.Cause, Severity.Medium, confidence), (finding.Role, finding.Severity, finding.Confidence));
    }

    // As in a dump with the heap that .NET 10 writes on Windows, which lacks the pointer before the code of a method that
    // the runtime's own walk does not show.
    [Theory]
    [MemberData(nameof(ClockCases))]
    public void Threads_in_code_that_the_dump_cannot_name_are_not_ruled_out(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        var corpusCase = CorpusCase.Load(id);
        string method = corpusCase.Facts["hotMethod"]!.GetValue<string>();
        HashSet<ulong> code = [];
        using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            foreach (ClrThread thread in session.Runtime!.Threads)
            {
                code.UnionWith(ThreadWalk.Frames(thread)
                    .Where(f => f.Method is { } running && ClrMapping.MethodName(running) == method)
                    .Select(f => session.Dac!.CodeHeaderAt(f.InstructionPointer)!.Start));
            }
        }

        Assert.NotEmpty(code);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            DumpMemory.Hide(copy, code.Select(static start => (start - sizeof(ulong), start)));

            RuleRun run = Assert.Single(Analyze(copy, corpusCase).Rules);

            Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.ImageNotFound), (run.Outcome, run.ReasonCode));
            Assert.StartsWith("3 threads run managed code, or native code that managed code called, that the runtime's walk of the stack does not show", run.Message, StringComparison.Ordinal);
            Assert.EndsWith("a full dump holds it.", run.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(copy);
        }
    }

    // As when a dump stops the thread with which the runtime compiles methods again while it reads what the garbage collector
    // can move. Here the runtime's threads that wait for work do.
    [Theory]
    [MemberData(nameof(WorkCases))]
    public void The_runtimes_own_threads_are_not_taken_for_threads_whose_code_is_not_shown(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        ulong[] modes;
        using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            IDataReader memory = session.Target.DataReader;
            Assert.SkipUnless(NativeStack.Supports(memory), $"{id}: native frames are not unwound on {memory.TargetPlatform} {memory.Architecture}.");
            ClrThread[] threads = [.. session.Runtime!.Threads.Where(static t => t.IsAlive)];
            Assert.SkipUnless(threads.Any(static t => t.GCMode == GCMode.Cooperative), $"{id}: no thread shows where the runtime keeps its mode.");
            ulong mode = Enumerable.Range(0, 256).Select(static i => (ulong)i * sizeof(uint)).First(
                at => threads.All(t => memory.Read(t.Address + at, out uint value) && value == (t.GCMode == GCMode.Cooperative ? 1u : 0)));
            modes = [.. threads.Where(static t => !ThreadWalk.Frames(t).Any(static f => f.Method is not null)).Select(t => t.Address + mode)];
        }

        Assert.NotEmpty(modes);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            foreach (ulong mode in modes)
            {
                DumpMemory.Write(copy, mode, BitConverter.GetBytes(1));
            }

            using (var session = DumpSession.Open(copy, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
            {
                Assert.All(session.Runtime!.Threads.Where(t => t.IsAlive && !ThreadWalk.Frames(t).Any(static f => f.Method is not null)), static t => Assert.Equal(GCMode.Cooperative, t.GCMode));
            }

            RuleRun[] expected = [.. Analyze(corpusCase.DumpPath, corpusCase, "DM0005", "DM0011").Rules];
            RuleRun[] runs = [.. Analyze(copy, corpusCase, "DM0005", "DM0011").Rules];

            Assert.Equal(expected.Select(static r => (r.Outcome, r.Message)), runs.Select(static r => (r.Outcome, r.Message)));
        }
        finally
        {
            File.Delete(copy);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Regex_matches_without_a_timeout_are_reported_with_their_input_and_the_work_queued_behind_them(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario is not ("regex-backtracking" or "regex-backtracking-compiled"))
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase.DumpPath, corpusCase);

        // A thread that calls often can be stopped in a stub of the runtime, whose stack ClrMD cannot walk: the finding
        // counts the threads whose stacks show the match, which the corpus makes at least two.
        string method = corpusCase.Facts["hotMethod"]!.GetValue<string>();
        Finding finding = Assert.Single(report.Findings);
        int[] threads = [.. finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ThreadGroupEvidence>().SelectMany(static g => g.Threads).Select(static t => t.ManagedThreadId)];
        Assert.Subset(corpusCase.Facts["hotThreads"]!.AsArray().Select(static t => t!.GetValue<int>()).ToHashSet(), threads.ToHashSet());
        Assert.InRange(threads.Length, 2, corpusCase.Facts["poolThreads"]!.GetValue<int>());
        Assert.Equal([Subject.Method(method)], finding.Subjects.Where(static s => s.Kind != SubjectKind.Trace));
        var (cpu, confidence) = Cpu(report, Times(corpusCase.DumpPath), finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ThreadGroupEvidence>().SelectMany(static g => g.Threads));
        Assert.Equal((Severity.Medium, confidence), (finding.Severity, finding.Confidence));
        Assert.Equal("{0} run a regular expression match without a timeout in {1} and wait for nothing.", finding.Message.Template);
        Assert.Equal([$"{threads.Length} threads", method], finding.Message.Arguments.Select(static a => a.Text));

        Dictionary<string, double> counters = finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>().ToDictionary(static c => c.Name, static c => c.Value);
        Assert.Equal(threads.Length, counters["regex-matches-without-timeout"]);
        Assert.Contains((int)counters["regex-input-length"], corpusCase.Facts["inputLengths"]!.AsArray().Select(static l => l!.GetValue<int>()));
        Assert.Equal(corpusCase.Facts["queuedRequests"]!.GetValue<int>(), counters["queued-work-items"]);
        // The pool keeps the CPU use it measured last, 0 before it first measures, which on macOS it may not have done.
        int measured;
        using (OpenDump dump = corpusCase.Open())
        {
            measured = dump.Runtime.ThreadPool?.CpuUtilization ?? 0;
        }

        if (measured > 0)
        {
            Assert.InRange(counters["thread-pool-cpu-utilization"], 1, 100);
            Assert.Equal(measured, counters["thread-pool-cpu-utilization"]);
        }
        else
        {
            Assert.DoesNotContain("thread-pool-cpu-utilization", counters.Keys);
        }

        Assert.Equal(cpu, counters.Where(static c => c.Key.StartsWith("cpu-", StringComparison.Ordinal)).Select(static c => (c.Key, c.Value)));
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void Without_the_heap_a_regex_match_is_reported_from_the_stacks_alone(string id)
    {
        var (corpusCase, variant) = CorpusCase.LoadVariant(id);
        if (corpusCase.Scenario is not ("regex-backtracking" or "regex-backtracking-compiled"))
        {
            return;
        }

        AnalysisReport report = Analyze(variant.Path, corpusCase);

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal([Subject.Method(corpusCase.Facts["hotMethod"]!.GetValue<string>())], finding.Subjects);
        Assert.Equal("{0} run {1} and wait for nothing.", finding.Message.Template);
        Evidence[] evidence = [.. finding.EvidenceIds.Select(e => report.Evidence[e])];
        var (cpu, confidence) = Cpu(report, Times(variant.Path), evidence.OfType<ThreadGroupEvidence>().SelectMany(static g => g.Threads));
        Assert.Equal(["running-threads", .. cpu.Select(static c => c.Name)], evidence.OfType<CounterEvidence>().Select(static c => c.Name));
        Assert.Equal(confidence, finding.Confidence);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_at_work_alone_in_its_method_is_named_but_not_reported(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        List<(int Thread, string Method)> alone = corpusCase.Scenario switch
        {
            "report-in-progress" => [.. corpusCase.Facts["runningMethods"]!.AsArray().Select(static r => (r!["thread"]!.GetValue<int>(), r["method"]!.GetValue<string>()))],
            "regex-scan" => [(corpusCase.Facts["scanThread"]!.GetValue<int>(), corpusCase.Facts["scanMethod"]!.GetValue<string>())],
            _ => [],
        };
        if (alone.Count == 0)
        {
            return;
        }

        // A stack stopped in a stub of the runtime shows no method, so its thread is not counted.
        using (OpenDump dump = corpusCase.Open())
        {
            alone.RemoveAll(a => !OpenDump.Frames(dump.Thread(a.Thread)).Contains(a.Method));
        }

        AnalysisReport report = Analyze(corpusCase.DumpPath, corpusCase);

        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
        alone.Sort();
        ThreadRef[] stacks = [.. run.EvidenceIds.Select(e => report.Evidence[e]).OfType<ThreadGroupEvidence>().Select(static g => Assert.Single(g.Threads))];
        Assert.Equal(alone.Select(static a => a.Thread), stacks.Select(static t => t.ManagedThreadId));
        Assert.Equal(alone.Select(static a => Subject.Method(a.Method)), run.Subjects);
        Assert.All(run.EvidenceIds.Skip(stacks.Length), e => Assert.Equal("thread-pool-cpu-utilization", Assert.IsType<CounterEvidence>(report.Evidence[e]).Name));

        // A thread alone is reported only when the dump records that it spent 90% of 10 seconds or more on a processor.
        IReadOnlyDictionary<uint, ThreadCpuTime> times = Times(corpusCase.DumpPath);
        string or = times.Count == 0 ? NoTimes
            : report.Dump.CapturedAt is null || stacks.Any(t => times.GetValueOrDefault(t.OSThreadId).Started is null) ? NoStart
            : NoneLong;
        string listed = string.Join(" and ", alone.Select(static a => string.Create(CultureInfo.InvariantCulture, $"thread {a.Thread} in {a.Method}")));
        Assert.Equal(
            alone.Count switch
            {
                0 => "No thread runs code of the program and waits for nothing.",
                1 => $"Only {listed} runs code of the program and waits for nothing. {NeedsTwo}{or}.",
                _ => string.Create(CultureInfo.InvariantCulture, $"{alone.Count} threads run code of the program and wait for nothing, each in a method of its own: {listed}. {NeedsTwo}{or}."),
            },
            run.Message);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_at_work_of_their_own_below_a_step_that_all_work_goes_through_are_not_reported_for_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "timed-queries-in-progress")
        {
            return;
        }

        // Both are in .NET's code, which the step called. The scenario's method started each with a lambda of its own.
        string step = corpusCase.Facts["step"]!.GetValue<string>();
        int[] threads = [.. corpusCase.Facts["queryThreads"]!.AsArray().Select(static t => t!.GetValue<int>()).Order()];
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            ThreadActivity[] running = [.. new ThreadStacks(session.Runtime!, session.Dac, TestContext.Current.CancellationToken).Activities.Where(HighCpuRule.WaitsForNothing)];
            Assert.Equal(threads, running.Select(static a => a.Thread.ManagedThreadId).Order());
            Assert.All(running, a => Assert.True(BusyMethods.OfProgram(a).Select(static f => SourceName.Of(f.Method)).FirstOrDefault() == step, Walk(session, a.Thread)));
        }

        RuleRun run = Assert.Single(Analyze(corpusCase.DumpPath, corpusCase).Rules);
        Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
        string listed = string.Join(" and ", threads.Select(static t => string.Create(CultureInfo.InvariantCulture, $"thread {t} in DumpMiner.Corpus.Scenarios.CalledByDelegateScenario.Arrange")));
        Assert.StartsWith($"2 threads run code of the program and wait for nothing, each in a method or a lambda of its own: {listed}. ", run.Message, StringComparison.Ordinal);
    }

    // The frames of a thread and why no more were found: the next dump of the program can be one whose stacks are walked to the end.
    private static string Walk(DumpSession session, ClrThread thread)
    {
        IDataReader memory = session.Target.DataReader;
        ClrStackFrame[] frames = [.. ThreadWalk.Frames(thread, includeContext: true)];
        using var modules = new NativeModuleSet([.. session.Target.EnumerateModules()], memory, static _ => null);
        IEnumerable<string> walked = NativeStack.Read(modules, memory, session.Runtime, thread.OSThreadId, frames, cut: false, TestContext.Current.CancellationToken).Select(e => e switch
        {
            RuntimeEntry { Index: var index, Note: var note } => $"{frames[index].InstructionPointer:x} {frames[index].Method?.Signature ?? frames[index].FrameName} {note}",
            NativeEntry native => $"{native.InstructionPointer:x} {native.Symbol()?.Name ?? Path.GetFileName(native.Module?.FileName)} {native.Note}",
            _ => e.ToString(),
        });
        return string.Create(CultureInfo.InvariantCulture, $"Thread {thread.ManagedThreadId}: {string.Join(" < ", walked.Select(static w => w.TrimEnd()))}");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_that_compute_in_a_library_are_found_and_the_method_that_called_a_library_of_the_program_is_named(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "password-hashing")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase.DumpPath, corpusCase);

        Assert.Equal(2, report.Findings.Count);
        foreach (JsonNode? group in corpusCase.Facts["groups"]!.AsArray())
        {
            string method = group!["method"]!.GetValue<string>();
            string? caller = group["caller"]?.GetValue<string>();
            Finding finding = Assert.Single(report.Findings, f => f.Subjects[0] == Subject.Method(method));
            Assert.Equal(caller is null ? "{0} run {1} and wait for nothing." : "{0} run {1}, called by {2}, and wait for nothing.", finding.Message.Template);
            Assert.Equal(new[] { method, caller }.OfType<string>().Select(Subject.Method), finding.Subjects);
            Assert.Equal(
                group["threads"]!.AsArray().Select(static t => t!.GetValue<int>()).Order(),
                finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ThreadGroupEvidence>().SelectMany(static g => g.Threads).Select(static t => t.ManagedThreadId).Order());
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Loops_that_read_a_closed_connection_are_found_wherever_in_a_read_they_are_caught(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "closed-connections")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase.DumpPath, corpusCase);

        // The method as the source names it, not the state machine's MoveNext.
        string method = corpusCase.Facts["hotMethod"]!.GetValue<string>();
        Finding finding = Assert.Single(report.Findings);
        Assert.Equal([Subject.Method(method)], finding.Subjects);
        Assert.Equal("{0} run {1} and wait for nothing.", finding.Message.Template);
        Assert.InRange(
            finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ThreadGroupEvidence>().Sum(static g => g.Threads.Count),
            2, corpusCase.Facts["loops"]!.GetValue<int>());
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_verdict_names_a_thread_that_keeps_a_processor_busy_alone(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "regex-scan")
        {
            return;
        }

        int measured;
        bool shown;
        string method = corpusCase.Facts["scanMethod"]!.GetValue<string>();
        using (OpenDump dump = corpusCase.Open())
        {
            measured = dump.Runtime.ThreadPool?.CpuUtilization ?? 0;
            shown = OpenDump.Frames(dump.Thread(corpusCase.Facts["scanThread"]!.GetValue<int>())).Contains(method);
        }

        AnalysisReport report = Analyze(corpusCase.DumpPath, corpusCase);

        // On Windows the pool measures the whole machine, which says nothing about this process.
        double busy = measured / 100.0 * corpusCase.Facts["processors"]!.GetValue<int>();
        string said = string.Create(
            CultureInfo.InvariantCulture,
            $"Only thread {corpusCase.Facts["scanThread"]} in {method} runs code of the program and waits for nothing, and the process kept about {busy:0.0} of {corpusCase.Facts["processors"]} processors busy when the thread pool last measured it.");
        Assert.Equal(!OperatingSystem.IsWindows() && shown && busy >= 0.75, report.Verdict.Text.Contains(said, StringComparison.Ordinal));
        if (OperatingSystem.IsLinux())
        {
            Assert.InRange(busy, 0.75, 1.5);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_that_wait_in_native_code_are_not_running(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "native-waits")
        {
            return;
        }

        RuleRun run = Assert.Single(Analyze(corpusCase.DumpPath, corpusCase).Rules);

        Assert.Equal((RuleOutcome.RuledOut, "No thread runs code of the program and waits for nothing."), (run.Outcome, run.Message));
    }

    /// <summary>
    /// The CPU time of each thread that the dump file records, by operating system thread ID: a Windows minidump records
    /// it, with when the thread started; createdump on Linux leaves it zero, and a Mach-O core has none.
    /// </summary>
    private static IReadOnlyDictionary<uint, ThreadCpuTime> Times(string dump)
    {
        IReadOnlyDictionary<uint, ThreadCpuTime> times = DumpMemoryMap.Read(dump)?.ThreadTimes ?? ReadOnlyDictionary<uint, ThreadCpuTime>.Empty;
        Assert.Equal(OperatingSystem.IsWindows(), times.Count > 0);
        return times;
    }

    /// <summary>
    /// The CPU counters that a finding on these threads cites, in order, and its confidence: their CPU time when the dump
    /// records it for each, the share of their lives it fills when the dump also records when each started, and medium
    /// confidence only when that share is 90% or more and each thread lived 10 seconds or more.
    /// </summary>
    private static (List<(string Name, double Value)> Counters, Confidence Confidence) Cpu(AnalysisReport report, IReadOnlyDictionary<uint, ThreadCpuTime> times, IEnumerable<ThreadRef> threads)
    {
        ThreadCpuTime[] recorded = [.. threads.Select(t => times.GetValueOrDefault(t.OSThreadId))];
        List<(string Name, double Value)> counters = [];
        if (recorded.Length == 0 || recorded.Contains(default))
        {
            return (counters, Confidence.Low);
        }

        TimeSpan used = recorded.Aggregate(TimeSpan.Zero, static (sum, t) => sum + t.Used);
        counters.Add(("cpu-time", Math.Floor(used.TotalMilliseconds)));
        if (report.Dump.CapturedAt is not { } captured || recorded.Any(static t => t.Started is null))
        {
            return (counters, Confidence.Low);
        }

        TimeSpan[] lives = [.. recorded.Select(t => captured - t.Started!.Value)];
        TimeSpan lived = lives.Aggregate(TimeSpan.Zero, static (sum, l) => sum + l);
        if (lived <= TimeSpan.Zero)
        {
            return (counters, Confidence.Low);
        }

        int share = (int)Math.Min(100, Math.Floor(used / lived * 100));
        counters.Add(("cpu-share", share));
        return (counters, share >= 90 && lives.All(static l => l >= TimeSpan.FromSeconds(10)) ? Confidence.Medium : Confidence.Low);
    }

    private static AnalysisReport Analyze(string dump, CorpusCase corpusCase) => Analyze(dump, corpusCase, "DM0011");

    private static AnalysisReport Analyze(string dump, CorpusCase corpusCase, params string[] rules) =>
        AnalysisRunner.CreateDefault().Analyze(
            dump,
            new AnalysisOptions { RuleIds = rules.ToHashSet(), Dump = corpusCase.OpenOptions },
            TestContext.Current.CancellationToken);
}
