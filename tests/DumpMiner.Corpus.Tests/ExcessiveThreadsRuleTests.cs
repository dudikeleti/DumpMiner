// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Rules;

namespace DumpMiner.Tests.Corpus;

/// <summary>DM0008 on the corpus: many threads outside the thread pool that run one method, and dedicated threads that are not too many.</summary>
public sealed class ExcessiveThreadsRuleTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Excessive_threads_rule_reports_only_labelled_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        AnalysisReport report = Analyze(corpusCase);

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        RuleRun run = Assert.Single(report.Rules);
        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => f.Problem == run.Problem).ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsMatchedBy(finding)));
        Assert.All(corpusCase.Expected.Where(f => f.Problem == run.Problem), label => Assert.Contains(report.Findings, label.IsMatchedBy));
        Assert.Equal(run.FindingIds.Count > 0 ? RuleOutcome.Found : RuleOutcome.RuledOut, run.Outcome);
        if (run.Outcome == RuleOutcome.RuledOut)
        {
            Assert.Matches(
                $@"^(No thread outside the thread pool runs a method of the program or of a library\.|No two threads outside the thread pool run the same method of the program or of a library\.|At most (?:[2-9]|[1-9]\d+) threads outside the thread pool run the same method, [^;]+; a finding needs {ExcessiveThreadsRule.MinThreads}\.)$",
                run.Message);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_for_each_client_is_counted_and_its_stack_shown(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["connectionThreads"] is not { } connectionThreads)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        int threads = connectionThreads.GetValue<int>();
        string method = corpusCase.Facts["threadMethod"]!.GetValue<string>();
        Finding finding = Assert.Single(report.Findings);
        Assert.Equal(Subject.Method(method), finding.Subjects[0]);
        Assert.All(finding.Subjects.Skip(1), static s => Assert.Equal(SubjectKind.Trace, s.Kind));
        Assert.Equal((FindingRole.Cause, Severity.Medium, Confidence.Medium), (finding.Role, finding.Severity, finding.Confidence));
        Assert.Equal("{0} outside the thread pool run {1} with the same stack.", finding.Message.Template);
        Assert.Equal([$"{threads} threads", method], finding.Message.Arguments.Select(static a => a.Text));

        CounterEvidence count = Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>());
        Assert.Equal(("threads-with-one-stack", (double)threads), (count.Name, count.Value));
        ThreadGroupEvidence stack = Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ThreadGroupEvidence>());
        Assert.Equal(threads, stack.Threads.Count);
        Assert.Contains(stack.Frames, f => f.Name == method);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_of_one_method_are_counted_together_whatever_they_wait_for(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["sameMethodThreads"] is not { } sameMethodThreads)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        int threads = sameMethodThreads.GetValue<int>();
        string method = corpusCase.Facts["sameMethod"]!.GetValue<string>();
        Finding finding = Assert.Single(report.Findings);
        Assert.Equal([Subject.Method(method)], finding.Subjects);
        CounterEvidence count = Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>());
        Assert.Equal(threads, count.Value);

        // The stacks are cited in the order of their threads, and the finding says so when there is only one.
        int[] stacks = [.. finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ThreadGroupEvidence>().Select(static s => s.Threads.Count)];
        Assert.InRange(stacks.Length, 1, 3);
        Assert.Equal(stacks.OrderDescending(), stacks);
        Assert.True(stacks.Sum() <= threads);
        Assert.Equal($"{threads} threads outside the thread pool run {method}{(stacks[0] == threads ? " with the same stack" : "")}.", finding.Message.Text);
        if (corpusCase.Facts["largestStack"] is { } largest)
        {
            Assert.Equal([largest.GetValue<int>(), threads - largest.GetValue<int>()], stacks);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_finding_names_the_traces_its_threads_work_for(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["traces"] is not JsonArray traces)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        // In the order the stack lists its threads: a trace once, with the activity of its first thread, and no trace for
        // hierarchical IDs. The threads work for more traces than a finding names.
        Finding finding = Assert.Single(report.Findings);
        ThreadGroupEvidence stack = Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ThreadGroupEvidence>());
        Dictionary<int, JsonNode> byThread = traces.ToDictionary(static t => t!["thread"]!.GetValue<int>(), static t => t!);
        List<JsonNode> listed = [.. stack.Threads.Select(t => byThread[t.ManagedThreadId])];
        List<JsonNode> expected = [.. listed.Where(static t => t["traceId"] is not null).DistinctBy(static t => t["traceId"]!.GetValue<string>()).Take(RuleContext.MaxTraces)];
        Assert.Equal(RuleContext.MaxTraces, expected.Count);

        // The threads up to the last trace include hierarchical IDs and threads of one trace, which the finding skips, and
        // the traces come from threads whose async locals the runtime keeps in fields, in an array and in a dictionary.
        List<JsonNode> read = listed[..(listed.IndexOf(expected[^1]) + 1)];
        Assert.Contains(read, static t => t["traceId"] is null);
        Assert.True(read.Count(static t => t["traceId"] is not null) > RuleContext.MaxTraces, "no two threads that work for one trace");
        Assert.Equal([3, 7, 21], expected.Select(static t => t["asyncLocals"]!.GetValue<int>()).Distinct().Order());

        Assert.Equal(expected.Select(static t => Subject.Trace(t["traceId"]!.GetValue<string>())), finding.Subjects.Where(static s => s.Kind == SubjectKind.Trace));
        Assert.Equal(
            expected.Select(static t => (
                t["thread"]!.GetValue<int>(),
                t["traceId"]!.GetValue<string>(),
                t["spanId"]!.GetValue<string>(),
                t["parentSpanId"]?.GetValue<string>(),
                t["operationName"]!.GetValue<string>(),
                (DateTimeOffset?)DateTimeOffset.Parse(t["startTime"]!.GetValue<string>(), CultureInfo.InvariantCulture))),
            finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ActivityEvidence>().Select(static a =>
                (a.Thread.ManagedThreadId, a.TraceId, a.SpanId, a.ParentSpanId, a.OperationName!, a.StartTime)));
        Assert.All(
            finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ActivityEvidence>(),
            static a => Assert.Equal($"Trace {a.TraceId}: the activity current on thread {a.Thread.ManagedThreadId}", a.Title));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_fixed_pool_of_workers_and_pollers_with_their_own_stacks_are_ruled_out(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["workers"] is not { } workers)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
        string method = corpusCase.Facts["workerMethod"]!.GetValue<string>();
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"At most {workers.GetValue<int>()} threads outside the thread pool run the same method, {method}; a finding needs {ExcessiveThreadsRule.MinThreads}."),
            run.Message);

        // Too few to be a problem, but enough for the verdict to say so.
        string fact = string.Create(CultureInfo.InvariantCulture, $"{workers.GetValue<int>()} threads outside the thread pool run {method} with the same stack.");
        Assert.Equal(fact, run.Notable);
        Assert.Contains(fact, report.Verdict.Text, StringComparison.Ordinal);
        ThreadGroupEvidence stack = Assert.IsType<ThreadGroupEvidence>(report.Evidence[Assert.Single(run.EvidenceIds)]);
        Assert.Equal(workers.GetValue<int>(), stack.Threads.Count);
        Assert.Equal([Subject.Method(method)], run.Subjects);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_of_the_pool_that_one_call_blocks_are_reported_with_the_loop_that_made_them(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["loopMethod"] is not { } loopMethod)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        // The thread that runs the loop does one of the downloads itself.
        Finding finding = Assert.Single(report.Findings);
        string method = corpusCase.Facts["blockingMethod"]!.GetValue<string>();
        CounterEvidence[] counters = [.. finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>()];
        Assert.Equal(["blocked-thread-pool-threads", "thread-pool-minimum-threads"], counters.Select(static c => c.Name));
        int threads = (int)counters[0].Value;
        Assert.InRange(threads, ExcessiveThreadsRule.MinPoolThreads, corpusCase.Facts["stores"]!.GetValue<int>());
        Assert.Equal(corpusCase.Facts["minimumThreads"]!.GetValue<int>(), counters[1].Value);
        Assert.Equal($"{threads} threads of the thread pool are blocked in {method} at the same time.", finding.Message.Text);
        Assert.Equal((FindingRole.Cause, Severity.Medium, Confidence.Medium), (finding.Role, finding.Severity, finding.Confidence));
        Assert.Equal([Subject.Method(method), Subject.Method(loopMethod.GetValue<string>())], finding.Subjects);
        Assert.InRange(finding.EvidenceIds.Count(e => report.Evidence[e] is ThreadGroupEvidence), 1, 3);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Thread_pool_threads_are_counted_apart_from_the_program_s_own(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["inspections"] is not { } inspections)
        {
            return;
        }

        // With a bar as low as the waiting pool threads, they are reported, and after them the dedicated workers, the schedulers
        // and each kind of poller, most threads first, then by method.
        string[] dedicated =
        [
            corpusCase.Facts["workerMethod"]!.GetValue<string>(),
            "System.Reactive.Concurrency.EventLoopScheduler.Run",
            .. corpusCase.Facts["pollerMethods"]!.AsArray().Select(static m => m!.GetValue<string>()).Order(StringComparer.Ordinal),
        ];
        AnalysisReport report = Analyze(corpusCase, minThreads: inspections.GetValue<int>(), maxFindings: dedicated.Length + 1);

        string inspecting = corpusCase.Facts["inspectionMethod"]!.GetValue<string>();
        Assert.Equal($"{inspections.GetValue<int>()} threads of the thread pool are blocked in {inspecting} at the same time.", report.Findings[0].Message.Text);
        Assert.Equal(dedicated.Select(Subject.Method), report.Findings.Skip(1).Select(static f => Assert.Single(f.Subjects)));

        // A method needs as many threads as the bar: the pollers of a kind of device make it, one more do not.
        int pollers = corpusCase.Facts["pollersPerDevice"]!.GetValue<int>();
        Assert.Equal(dedicated.Length, Analyze(corpusCase, minThreads: pollers).Findings.Count);
        Assert.Equal(dedicated.Take(2).Select(Subject.Method), Analyze(corpusCase, minThreads: pollers + 1).Findings.Select(static f => Assert.Single(f.Subjects)));
    }

    private static AnalysisReport Analyze(CorpusCase corpusCase, int? minThreads = null, int maxFindings = HeapFindings.MaxFindings) =>
        (minThreads is { } bar ? new AnalysisRunner([new ExcessiveThreadsRule(bar, maxFindings)]) : AnalysisRunner.CreateDefault()).Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { RuleIds = new HashSet<string> { "DM0008" }, Dump = corpusCase.OpenOptions },
            TestContext.Current.CancellationToken);
}
