// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Evaluation;
using static DumpMiner.Tests.Evaluation.Build;

namespace DumpMiner.Tests.Evaluation;

public sealed class CaseScorerTests
{
    private static readonly CaseLabels Deadlock = Labels(
        "deadlock.net11.0",
        [Expect("deadlock", Subject.Thread(4), Subject.Thread(5), Subject.Type("Shop.Account"))],
        [Expect("lock-contention", Subject.Type("Shop.Account"))]);

    [Fact]
    public void Finding_with_the_problem_and_every_subject_is_a_hit_even_when_it_names_more()
    {
        var report = Report(
            [Rule("DM0010", "deadlock")],
            [Finding("F1", "DM0010", "deadlock", Subject.Thread(5), Subject.Thread(4), Subject.Type("Shop.Account"), Subject.Method("Shop.Ledger.Transfer"))]);

        var result = CaseScorer.Score(Deadlock, report);

        Assert.Equal(FindingVerdict.Hit, Assert.Single(result.Findings).Verdict);
        Assert.Equal(["DM0010"], Assert.Single(result.Expected).FoundBy);
        Assert.Equal(new Counts { TruePositives = 1 }, Assert.Single(result.Rules).Counts);
    }

    [Fact]
    public void Right_problem_with_the_wrong_threads_is_a_false_positive_and_a_miss()
    {
        var report = Report(
            [Rule("DM0010", "deadlock")],
            [Finding("F1", "DM0010", "deadlock", Subject.Thread(4), Subject.Thread(6), Subject.Type("Shop.Account"))]);

        var result = CaseScorer.Score(Deadlock, report);

        Assert.Equal(FindingVerdict.WrongSubjects, Assert.Single(result.Findings).Verdict);
        Assert.Equal(["DM0010"], Assert.Single(result.Expected).MissedBy);
        Assert.Equal(new Counts { FalsePositives = 1, FalseNegatives = 1 }, Assert.Single(result.Rules).Counts);
    }

    [Fact]
    public void Problem_the_case_does_not_label_is_unexpected()
    {
        var report = Report([Rule("DM0020", "memory-growth")], [Finding("F1", "DM0020", "memory-growth", Subject.Field("Shop.Cache.Items"))]);

        var result = CaseScorer.Score(Deadlock, report);

        Assert.Equal(FindingVerdict.Unexpected, Assert.Single(result.Findings).Verdict);
        Assert.Equal(new Counts { FalsePositives = 1 }, Assert.Single(result.Rules).Counts);
    }

    [Fact]
    public void Tolerated_finding_counts_only_with_its_subjects()
    {
        var report = Report(
            [Rule("DM0011", "lock-contention")],
            [
                Finding("F1", "DM0011", "lock-contention", Subject.Type("Shop.Account")),
                Finding("F2", "DM0011", "lock-contention", Subject.Type("Shop.Order")),
            ]);

        var result = CaseScorer.Score(Deadlock, report);

        Assert.Equal([FindingVerdict.Tolerated, FindingVerdict.WrongSubjects], result.Findings.Select(f => f.Verdict));
        Assert.Equal(new Counts { Tolerated = 1, FalsePositives = 1, ToleratedLabelsFound = 1 }, Assert.Single(result.Rules).Counts);
    }

    [Fact]
    public void Rule_that_misses_a_tolerated_label_of_its_problem_misses_its_problem()
    {
        var ruledOut = CaseScorer.Score(Deadlock, Report([Rule("DM0011", "lock-contention", RuleOutcome.RuledOut)], []));
        var otherProblem = CaseScorer.Score(Deadlock, Report([Rule("DM0010", "deadlock", RuleOutcome.RuledOut)], []));

        Assert.Equal(new Counts { ToleratedLabelsMissed = 1, RuledOutWrongly = 1 }, Assert.Single(ruledOut.Rules).Counts);
        Assert.Equal(new Counts { FalseNegatives = 1, RuledOutWrongly = 1 }, Assert.Single(otherProblem.Rules).Counts);
    }

    [Fact]
    public void Label_that_another_rule_of_its_problem_found_is_not_a_miss_of_the_others()
    {
        var growth = Labels(
            "memory-cache-unbounded.net11.0",
            [Expect("memory-growth", Subject.Field("Shop.PageCache._cache"), Subject.Type("Shop.Page"))],
            [Expect("memory-growth", Subject.Field("Shop.Catalog._items"))]);
        var report = Report(
            [Rule("DM0101", "memory-growth", RuleOutcome.RuledOut), Rule("DM0107", "memory-growth"), Rule("DM0108", "memory-growth", RuleOutcome.RuledOut)],
            [Finding("F1", "DM0107", "memory-growth", Subject.Field("Shop.PageCache._cache"), Subject.Type("Shop.Page"))]);

        var result = CaseScorer.Score(growth, report);

        Assert.Equal(["DM0107"], result.Expected[0].FoundBy);
        Assert.Equal(["DM0101", "DM0108"], result.Expected[0].MissedBy);
        Assert.Equal(new Counts { ToleratedLabelsMissed = 1, RuledOutWrongly = 1 }, result.Rules[0].Counts);
        Assert.Equal(new Counts { TruePositives = 1, ToleratedLabelsMissed = 1 }, result.Rules[1].Counts);
        Assert.Equal(new Counts { ToleratedLabelsMissed = 1, RuledOutWrongly = 1 }, result.Rules[2].Counts);
    }

    [Fact]
    public void Rule_that_cites_an_earlier_finding_finds_the_labels_of_its_problem_that_the_finding_names()
    {
        var leak = Labels(
            "event-leak.net11.0",
            [Expect("memory-leak", Subject.Type("Shop.Widget"), Subject.Field("Shop.Feed.Changed"))],
            [Expect("large-retention", Subject.Field("Shop.Feed.Changed")), Expect("large-retention", Subject.Field("Shop.Feed.Instance"))]);
        var report = Report(
            [Rule("DM0100", "memory-leak") with { FindingIds = ["F1"] }, Rule("DM0102", "large-retention") with { FindingIds = ["F1"] }],
            [Finding("F1", "DM0100", "memory-leak", Subject.Type("Shop.Widget"), Subject.Field("Shop.Feed.Changed"))]);

        var result = CaseScorer.Score(leak, report);

        Assert.Equal(FindingVerdict.Hit, Assert.Single(result.Findings).Verdict);
        Assert.Equal(["DM0100"], Assert.Single(result.Expected).FoundBy);
        Assert.Equal(new Counts { TruePositives = 1 }, result.Rules[0].Counts);
        Assert.Equal(new Counts { ToleratedLabelsFound = 1, ToleratedLabelsMissed = 1 }, result.Rules[1].Counts);
    }

    [Fact]
    public void Second_matching_finding_of_the_same_rule_is_a_duplicate_not_a_false_positive()
    {
        var subjects = new[] { Subject.Thread(4), Subject.Thread(5), Subject.Type("Shop.Account") };
        var report = Report(
            [Rule("DM0010", "deadlock")],
            [Finding("F1", "DM0010", "deadlock", subjects), Finding("F2", "DM0010", "deadlock", subjects)]);

        var result = CaseScorer.Score(Deadlock, report);

        Assert.Equal([FindingVerdict.Hit, FindingVerdict.Duplicate], result.Findings.Select(f => f.Verdict));
        Assert.Equal(new Counts { TruePositives = 1, Duplicates = 1 }, Assert.Single(result.Rules).Counts);
    }

    [Fact]
    public void Each_rule_that_finds_an_expected_finding_scores_a_hit()
    {
        var subjects = new[] { Subject.Thread(4), Subject.Thread(5), Subject.Type("Shop.Account") };
        var report = Report(
            [Rule("DM0010", "deadlock"), Rule("DM0012", "deadlock")],
            [Finding("F1", "DM0010", "deadlock", subjects), Finding("F2", "DM0012", "deadlock", subjects)]);

        var result = CaseScorer.Score(Deadlock, report);

        Assert.All(result.Findings, f => Assert.Equal(FindingVerdict.Hit, f.Verdict));
        Assert.Equal(["DM0010", "DM0012"], Assert.Single(result.Expected).FoundBy);
    }

    [Fact]
    public void Ruling_out_an_expected_problem_is_a_confident_miss()
    {
        var report = Report([Rule("DM0010", "deadlock", RuleOutcome.RuledOut)], []);

        var result = CaseScorer.Score(Deadlock, report);

        Assert.Equal(new Counts { FalseNegatives = 1, RuledOutWrongly = 1 }, Assert.Single(result.Rules).Counts);
    }

    [Fact]
    public void Failed_rule_misses_and_counts_the_failure()
    {
        var report = Report([Rule("DM0010", "deadlock", RuleOutcome.Failed)], [], AnalysisStatus.Partial);

        var result = CaseScorer.Score(Deadlock, report);

        Assert.Equal(new Counts { FalseNegatives = 1, Failures = 1 }, Assert.Single(result.Rules).Counts);
    }

    [Theory]
    [InlineData(RuleOutcome.NotApplicable)]
    [InlineData(RuleOutcome.Inconclusive)]
    [InlineData(RuleOutcome.Skipped)]
    public void Rule_that_did_not_apply_is_not_scored(RuleOutcome outcome)
    {
        var report = Report([Rule("DM0010", "deadlock", outcome)], []);

        var result = CaseScorer.Score(Deadlock, report);

        Assert.Equal(new Counts(), Assert.Single(result.Rules).Counts);
        Assert.Empty(Assert.Single(result.Expected).MissedBy);
    }

    [Theory]
    [InlineData(AnalysisStatus.Complete, new[] { RuleOutcome.RuledOut }, true)]
    [InlineData(AnalysisStatus.Partial, new[] { RuleOutcome.RuledOut, RuleOutcome.Inconclusive }, true)]
    [InlineData(AnalysisStatus.Partial, new[] { RuleOutcome.Inconclusive, RuleOutcome.Failed }, false)]
    [InlineData(AnalysisStatus.Partial, new[] { RuleOutcome.Inconclusive, RuleOutcome.Cancelled }, false)]
    [InlineData(AnalysisStatus.Partial, new[] { RuleOutcome.RuledOut }, false)]
    public void A_case_finished_when_every_rule_ran_to_its_end_even_one_that_could_not_decide(AnalysisStatus status, RuleOutcome[] outcomes, bool finished)
    {
        var report = Report([.. outcomes.Select((o, i) => Rule($"DM001{i}", "deadlock", o))], [], status);

        Assert.Equal(finished, CaseScorer.Score(Deadlock, report).Finished());
    }

    [Fact]
    public void A_failed_case_did_not_finish() => Assert.False(CaseScorer.Failed(Deadlock, "The dump could not be read.").Finished());

    [Fact]
    public void Silent_rule_on_a_case_without_its_problem_scores_nothing()
    {
        var idle = Labels("idle.net11.0", []);

        var result = CaseScorer.Score(idle, Report([Rule("DM0010", "deadlock", RuleOutcome.RuledOut)], []));

        Assert.Equal(new Counts(), Assert.Single(result.Rules).Counts);
    }
}
