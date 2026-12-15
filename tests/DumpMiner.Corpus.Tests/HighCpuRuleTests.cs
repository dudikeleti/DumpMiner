// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Corpus;

/// <summary>DM0011 on the corpus: threads that spin in one method, regular expressions without a timeout, and work that ends.</summary>
public sealed class HighCpuRuleTests
{
    private const string RanAlone = "One dump cannot tell work that ends from a loop that does not, so a finding needs 2 threads in one method, or the CPU time of a thread that runs alone, which the dump does not record.";

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public static TheoryData<string> Variants => CorpusCase.VariantIds();

    [Theory]
    [MemberData(nameof(Cases))]
    public void High_cpu_rule_reports_only_labelled_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        AnalysisReport report = Analyze(corpusCase.DumpPath, corpusCase);

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        RuleRun run = Assert.Single(report.Rules);
        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => f.Problem == run.Problem).ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsMatchedBy(finding)));
        Assert.All(corpusCase.Expected.Where(f => f.Problem == run.Problem), label => Assert.Contains(report.Findings, label.IsMatchedBy));
        Assert.Equal(run.FindingIds.Count > 0 ? RuleOutcome.Found : RuleOutcome.RuledOut, run.Outcome);
        if (run.Outcome == RuleOutcome.RuledOut)
        {
            Assert.Matches(
                $@"^(No thread runs code of the program and waits for nothing\.|(Only thread \d+ in \S+ runs|\d+ threads run) code of the program and wait(s)? for nothing.*\. {System.Text.RegularExpressions.Regex.Escape(RanAlone)})$",
                run.Message);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Threads_that_spin_in_one_method_are_counted_and_their_stack_shown(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Scenario != "hot-loop")
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase.DumpPath, corpusCase);

        string method = corpusCase.Facts["hotMethod"]!.GetValue<string>();
        int[] threads = [.. corpusCase.Facts["hotThreads"]!.AsArray().Select(static t => t!.GetValue<int>()).Order()];
        Finding finding = Assert.Single(report.Findings);
        Assert.Equal([Subject.Method(method)], finding.Subjects);
        // Nothing shows that the loop does not end: no CPU times in the dump, no regular expression.
        Assert.Equal((FindingRole.Cause, Severity.Medium, Confidence.Low), (finding.Role, finding.Severity, finding.Confidence));
        Assert.Equal("{0} run {1} and wait for nothing.", finding.Message.Template);
        Assert.Equal([$"{threads.Length} threads", method], finding.Message.Arguments.Select(static a => a.Text));
        Assert.StartsWith("One dump shows one moment", finding.Doubt, StringComparison.Ordinal);

        // Dedicated threads: the dump has no CPU times and the finding cites no thread pool.
        Evidence[] evidence = [.. finding.EvidenceIds.Select(e => report.Evidence[e])];
        CounterEvidence count = Assert.IsType<CounterEvidence>(Assert.Single(evidence, e => e is CounterEvidence));
        Assert.Equal(("running-threads", (double)threads.Length), (count.Name, count.Value));
        Assert.Same(count, report.Evidence[finding.Message.Arguments[0].EvidenceId!]);
        ThreadGroupEvidence stack = Assert.Single(evidence.OfType<ThreadGroupEvidence>());
        Assert.Same(stack, report.Evidence[finding.Message.Arguments[1].EvidenceId!]);
        Assert.Equal(threads, stack.Threads.Select(static t => t.ManagedThreadId).Order());
        Assert.Equal(method, stack.Frames[0].Name);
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
        Assert.Equal((Severity.Medium, Confidence.Low), (finding.Severity, finding.Confidence));
        Assert.Equal("{0} run a regular expression match without a timeout in {1} and wait for nothing.", finding.Message.Template);
        Assert.Equal([$"{threads.Length} threads", method], finding.Message.Arguments.Select(static a => a.Text));

        Dictionary<string, double> counters = finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>().ToDictionary(static c => c.Name, static c => c.Value);
        Assert.Equal(threads.Length, counters["regex-matches-without-timeout"]);
        Assert.Contains((int)counters["regex-input-length"], corpusCase.Facts["inputLengths"]!.AsArray().Select(static l => l!.GetValue<int>()));
        Assert.Equal(corpusCase.Facts["queuedRequests"]!.GetValue<int>(), counters["queued-work-items"]);
        Assert.InRange(counters["thread-pool-cpu-utilization"], 1, 100);
        Assert.DoesNotContain("cpu-time", counters.Keys);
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
        Assert.Equal(["running-threads"], finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>().Select(static c => c.Name));
        Assert.Equal(Confidence.Low, finding.Confidence);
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
        string listed = string.Join(" and ", alone.Select(static a => string.Create(CultureInfo.InvariantCulture, $"thread {a.Thread} in {a.Method}")));
        Assert.Equal(
            alone.Count switch
            {
                0 => "No thread runs code of the program and waits for nothing.",
                1 => $"Only {listed} runs code of the program and waits for nothing. {RanAlone}",
                _ => string.Create(CultureInfo.InvariantCulture, $"{alone.Count} threads run code of the program and wait for nothing, each in a method of its own: {listed}. {RanAlone}"),
            },
            run.Message);
        Assert.Equal(alone.Select(static a => Subject.Method(a.Method)), run.Subjects);
        Assert.Equal(alone.Select(static a => a.Thread), run.EvidenceIds.Select(e => Assert.Single(Assert.IsType<ThreadGroupEvidence>(report.Evidence[e]).Threads).ManagedThreadId));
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

    private static AnalysisReport Analyze(string dump, CorpusCase corpusCase) =>
        AnalysisRunner.CreateDefault().Analyze(
            dump,
            new AnalysisOptions { RuleIds = new HashSet<string> { "DM0011" }, Dump = corpusCase.OpenOptions },
            TestContext.Current.CancellationToken);
}
