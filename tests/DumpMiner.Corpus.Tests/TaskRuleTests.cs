// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Corpus;

/// <summary>Checks the rules that read tasks from the heap against the labels and facts of every corpus dump.</summary>
public sealed class TaskRuleTests
{
    private static readonly string[] TaskRules = ["DM0009"];

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Task_rules_report_only_labelled_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        AnalysisReport report = Analyze(corpusCase);

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        var problems = report.Rules.Select(r => r.Problem).ToHashSet();
        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => problems.Contains(f.Problem)).ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsMatchedBy(finding)));
        Assert.All(corpusCase.Expected.Where(f => problems.Contains(f.Problem)), label => Assert.Contains(report.Findings, label.IsMatchedBy));
        Assert.All(report.Rules, run => Assert.Equal(run.FindingIds.Count > 0 ? RuleOutcome.Found : RuleOutcome.RuledOut, run.Outcome));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Faulted_tasks_are_counted_with_those_already_unreachable(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["keptFaulted"] is not { } kept)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        Finding finding = Assert.Single(report.Findings);
        long dropped = corpusCase.Facts["droppedFaulted"]!.GetValue<long>();
        double faulted = Counter(report, finding, "unobserved-faulted-tasks");
        double unreachable = Counter(report, finding, "unreachable-unobserved-faulted-tasks");
        if (corpusCase.Facts["noGcRegion"]!.GetValue<bool>())
        {
            // A stale address of a dropped task left on a stack makes it look referenced, so a few can look reachable.
            Assert.Equal(kept.GetValue<long>() + dropped, faulted);
            Assert.InRange(unreachable, dropped - (dropped / 10), dropped);
        }
        else
        {
            Assert.InRange(faulted, kept.GetValue<long>(), kept.GetValue<long>() + dropped);
        }

        string method = corpusCase.Facts["faultedMethod"]!.GetValue<string>();
        string exceptionType = corpusCase.Facts["exceptionType"]!.GetValue<string>();
        Assert.Equal("{0} of {1} faulted with {2}, and no code observed the exception.", finding.Message.Template);
        Assert.Equal($"{faulted} tasks of {method} faulted with {exceptionType}, and no code observed the exception.", finding.Message.Text);

        ExceptionEvidence exception = Assert.Single(finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ExceptionEvidence>());
        Assert.Equal(exceptionType, exception.Exception.Type);
        Assert.Contains(finding.Subjects, s => s.Kind == SubjectKind.Method && s.Id == corpusCase.Facts["throwingMethod"]!.GetValue<string>());
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Observed_faults_and_those_held_by_pending_WhenAll_tasks_are_ruled_out(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["observedFaulted"] is not { } observed)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
        Assert.Contains($"{observed.GetValue<int>()} tasks observed, {corpusCase.Facts["heldByPendingBatches"]!.GetValue<int>()} tasks held by pending tasks", run.Message, StringComparison.Ordinal);
    }

    private static AnalysisReport Analyze(CorpusCase corpusCase) =>
        AnalysisRunner.CreateDefault().Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { RuleIds = TaskRules.ToHashSet(), Dump = corpusCase.OpenOptions },
            TestContext.Current.CancellationToken);

    private static double Counter(AnalysisReport report, Finding finding, string name) =>
        finding.EvidenceIds.Select(id => report.Evidence[id]).OfType<CounterEvidence>().Single(c => c.Name == name).Value;
}
