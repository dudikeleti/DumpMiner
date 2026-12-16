// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Evaluation;
using static DumpMiner.Tests.Evaluation.Build;

namespace DumpMiner.Tests.Evaluation;

public sealed class EvaluatorTests
{
    private static readonly Subject[] Cycle = [Subject.Thread(4), Subject.Thread(5)];

    [Fact]
    public void Rule_accuracy_sums_cases_and_splits_by_os_and_runtime()
    {
        using var corpus = new TempCorpus();
        var cases = new[]
        {
            corpus.Add(Labels("deadlock.net10.0", [Expect("deadlock", Cycle)], targetFramework: "net10.0")),
            corpus.Add(Labels("deadlock.net11.0", [Expect("deadlock", Cycle)])),
            corpus.Add(Labels("busy-lock.net11.0", [])),
        };
        var reports = new Dictionary<string, AnalysisReport>
        {
            ["deadlock.net10.0"] = Report([Rule("DM0010", "deadlock")], [Finding("F1", "DM0010", "deadlock", Cycle)]),
            ["deadlock.net11.0"] = Report([Rule("DM0010", "deadlock", RuleOutcome.RuledOut)], []),
            ["busy-lock.net11.0"] = Report([Rule("DM0010", "deadlock")], [Finding("F1", "DM0010", "deadlock", Subject.Thread(7))]),
        };

        var report = Evaluator.Evaluate(cases, (c, _) => reports[c.Labels.Case], Tool, TestContext.Current.CancellationToken);

        var rule = Assert.Single(report.Rules);
        Assert.Equal(3, rule.Cases);
        Assert.Equal(new Counts { TruePositives = 1, FalsePositives = 1, FalseNegatives = 1, RuledOutWrongly = 1 }, rule.Accuracy.Counts);
        Assert.Equal(new Ratio(1, 2), rule.Accuracy.Precision);
        Assert.Equal(new Ratio(1, 2), rule.Accuracy.Recall);
        Assert.Equal([("linux", "net10.0", 1), ("linux", "net11.0", 2)], rule.Slices.Select(s => (s.Os, s.TargetFramework, s.Cases)));
        Assert.Equal(new Counts { FalsePositives = 1, FalseNegatives = 1, RuledOutWrongly = 1 }, rule.Slices[1].Accuracy.Counts);
    }

    [Fact]
    public void Tolerated_labels_count_toward_the_recall_of_a_rule_but_not_of_its_problem()
    {
        using var corpus = new TempCorpus();
        var cases = new[]
        {
            corpus.Add(Labels("deadlock.net11.0", [Expect("deadlock", Cycle)], [Expect("lock-contention", Subject.Type("Shop.Account"))])),
            corpus.Add(Labels("busy-lock.net11.0", [], [Expect("lock-contention", Subject.Type("Shop.Warehouse"))])),
        };
        var reports = new Dictionary<string, AnalysisReport>
        {
            ["deadlock.net11.0"] = Report([Rule("DM0011", "lock-contention", RuleOutcome.RuledOut)], []),
            ["busy-lock.net11.0"] = Report(
                [Rule("DM0011", "lock-contention")],
                [Finding("F1", "DM0011", "lock-contention", Subject.Type("Shop.Warehouse"))]),
        };

        var report = Evaluator.Evaluate(cases, (c, _) => reports[c.Labels.Case], Tool, TestContext.Current.CancellationToken);

        Assert.Equal(new Ratio(1, 2), Assert.Single(report.Rules).Accuracy.Recall);
        Assert.Equal(new Ratio(0, 0), Assert.Single(report.Problems, p => p.Problem == "lock-contention").Accuracy.Recall);
        Assert.Equal(new Ratio(0, 1), report.Overall.Recall);
    }

    [Fact]
    public void Inconclusive_run_is_counted_but_not_scored()
    {
        using var corpus = new TempCorpus();
        var cases = new[] { corpus.Add(Labels("deadlock.net11.0", [Expect("deadlock", Cycle)])) };

        var report = Evaluator.Evaluate(
            cases,
            (_, _) => Report([Rule("DM0010", "deadlock", RuleOutcome.Inconclusive)], [], AnalysisStatus.Partial),
            Tool,
            TestContext.Current.CancellationToken);

        var rule = Assert.Single(report.Rules);
        Assert.Equal((0, 1, 1), (rule.Cases, rule.NotApplicable, rule.Inconclusive));
        Assert.Equal(new Counts(), rule.Accuracy.Counts);
        Assert.Equal(new Counts { FalseNegatives = 1 }, Assert.Single(report.Problems).Accuracy.Counts);
    }

    // The corpus has .NET Framework cases on Windows only.
    [Fact]
    public void A_check_that_does_not_read_NET_Framework_is_counted_as_inconclusive_and_not_scored()
    {
        using var corpus = new TempCorpus();
        var cases = new[]
        {
            corpus.Add(Labels("sync-over-async.net48", [Expect("thread-pool-starvation", Subject.Type("Shop.Worker"))], os: "windows", targetFramework: "net48")),
        };

        var report = Evaluator.Evaluate(
            cases,
            (_, _) => Report(
                [Rule("DM0007", "thread-pool-starvation", RuleOutcome.Inconclusive) with { ReasonCode = OutcomeReason.RuntimeNotSupported }, Rule("DM0003", "deadlock", RuleOutcome.RuledOut)],
                [],
                AnalysisStatus.Partial),
            Tool,
            TestContext.Current.CancellationToken);

        RuleAccuracy starvation = report.Rules.Single(r => r.RuleId == "DM0007");
        Assert.Equal((0, 1, 1), (starvation.Cases, starvation.NotApplicable, starvation.Inconclusive));
        Assert.Equal(new Counts(), starvation.Accuracy.Counts);
        Assert.Empty(starvation.Slices);
        RuleAccuracy deadlock = report.Rules.Single(r => r.RuleId == "DM0003");
        Assert.Equal((1, 0, 0), (deadlock.Cases, deadlock.NotApplicable, deadlock.Inconclusive));
        Assert.Equal(new Counts { FalseNegatives = 1 }, report.Problems.Single(p => p.Problem == "thread-pool-starvation").Accuracy.Counts);
        CaseResult result = Assert.Single(report.Cases);
        Assert.Empty(Assert.Single(result.Expected).MissedBy);
        Assert.Equal(AnalysisStatus.Partial, result.Status);
        Assert.True(result.Finished());
    }

    [Fact]
    public void Problem_without_a_rule_is_reported_as_uncovered()
    {
        using var corpus = new TempCorpus();
        var cases = new[] { corpus.Add(Labels("deadlock.net11.0", [Expect("deadlock", Cycle)])) };

        var report = Evaluator.Evaluate(cases, (_, _) => Report([], []), Tool, TestContext.Current.CancellationToken);

        var problem = Assert.Single(report.Problems);
        Assert.Equal("deadlock", problem.Problem);
        Assert.Empty(problem.Rules);
        Assert.Equal(new Counts { FalseNegatives = 1 }, problem.Accuracy.Counts);
        Assert.Empty(Assert.Single(report.Cases).Expected[0].MissedBy);
    }

    [Fact]
    public void Two_rules_finding_the_same_problem_count_once_overall()
    {
        using var corpus = new TempCorpus();
        var cases = new[] { corpus.Add(Labels("deadlock.net11.0", [Expect("deadlock", Cycle)])) };
        var analysis = Report(
            [Rule("DM0010", "deadlock"), Rule("DM0012", "deadlock")],
            [Finding("F1", "DM0010", "deadlock", Cycle), Finding("F2", "DM0012", "deadlock", Cycle)]);

        var report = Evaluator.Evaluate(cases, (_, _) => analysis, Tool, TestContext.Current.CancellationToken);

        Assert.Equal(new Counts { TruePositives = 1, Duplicates = 1 }, report.Overall.Counts);
        Assert.All(report.Rules, r => Assert.Equal(1, r.Accuracy.Counts.TruePositives));
    }

    [Fact]
    public void Case_that_cannot_be_analysed_is_reported_and_left_out_of_the_counts()
    {
        using var corpus = new TempCorpus();
        var cases = new[]
        {
            corpus.Add(Labels("deadlock.net11.0", [Expect("deadlock", Cycle)])),
            corpus.Add(Labels("idle.net11.0", [])),
        };

        var report = Evaluator.Evaluate(
            cases,
            (c, _) => c.Labels.Case == "idle.net11.0" ? Report([], [], AnalysisStatus.Failed) : throw new InvalidDataException("not a dump"),
            Tool,
            TestContext.Current.CancellationToken);

        Assert.Equal((2, 0, 2), (report.Corpus.Cases, report.Corpus.Analyzed, report.Corpus.Failed));
        Assert.Equal(["InvalidDataException: not a dump", "No problem found."], report.Cases.Select(c => c.Error));
        Assert.Empty(report.Problems);
        Assert.Null(report.Timing.TotalMs);
    }

    [Fact]
    public void Cancellation_stops_the_evaluation()
    {
        using var corpus = new TempCorpus();
        var cases = new[] { corpus.Add(Labels("idle.net11.0", [])) };

        Assert.Throws<OperationCanceledException>(() =>
            Evaluator.Evaluate(cases, (_, token) => throw new OperationCanceledException(token), Tool, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Timing_gives_the_median_and_maximum()
    {
        using var corpus = new TempCorpus();
        var cases = new[] { corpus.Add(Labels("a.net11.0", [])), corpus.Add(Labels("b.net11.0", [])), corpus.Add(Labels("c.net11.0", [])) };
        var totals = new Dictionary<string, double> { ["a.net11.0"] = 30, ["b.net11.0"] = 10, ["c.net11.0"] = 20 };

        var report = Evaluator.Evaluate(cases, (c, _) => Report([], [], totalMs: totals[c.Labels.Case]), Tool, TestContext.Current.CancellationToken);

        Assert.Equal(new Distribution(20, 30), report.Timing.TotalMs);
        Assert.Equal(new Distribution(10, 15), report.Timing.FirstVerdictMs);
        Assert.All(report.Timing.Cases, t => Assert.Equal(16, t.DumpBytes));
    }

    [Fact]
    public void Report_serializes_enums_as_kebab_case_and_leaves_no_property_out()
    {
        using var corpus = new TempCorpus();
        var cases = new[] { corpus.Add(Labels("busy-lock.net11.0", [])) };
        var analysis = Report([Rule("DM0010", "deadlock")], [Finding("F1", "DM0010", "deadlock", Subject.Thread(7))]);

        string json = JsonSerializer.Serialize(Evaluator.Evaluate(cases, (_, _) => analysis, Tool, TestContext.Current.CancellationToken), EvaluationJsonContext.Default.EvaluationReport);

        Assert.Contains("\"verdict\": \"unexpected\"", json, StringComparison.Ordinal);
        Assert.Contains("\"error\": null", json, StringComparison.Ordinal);
        Assert.Contains("\"precision\": {", json, StringComparison.Ordinal);
    }
}
