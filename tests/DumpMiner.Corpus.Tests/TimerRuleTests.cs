// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Corpus;

/// <summary>DM0105 on the corpus: timers that keep dropped objects alive, and timers whose objects are in use.</summary>
public sealed class TimerRuleTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Timer_rules_report_only_labelled_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        AnalysisReport report = Analyze(corpusCase);

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        RuleRun run = Assert.Single(report.Rules);
        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => f.Problem == run.Problem).ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsMatchedBy(finding)));
        Assert.All(corpusCase.Expected.Where(f => f.Problem == run.Problem), label => Assert.Contains(report.Findings, label.IsMatchedBy));
        Assert.Equal(run.FindingIds.Count > 0 ? RuleOutcome.Found : RuleOutcome.RuledOut, run.Outcome);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_dropped_object_is_counted_once_with_the_memory_it_keeps(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        string[] groups = [.. corpusCase.Facts.Select(static fact => fact.Key).Where(static key => key.EndsWith("Callback", StringComparison.Ordinal)).Select(static key => key[..^"Callback".Length])];
        if (groups.Length == 0)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        Assert.Equal(groups.Length, report.Findings.Count);
        foreach (string group in groups)
        {
            string method = corpusCase.Facts[$"{group}Callback"]!.GetValue<string>();
            int count = corpusCase.Facts[$"{group}s"]!.GetValue<int>();
            Finding finding = Assert.Single(report.Findings, f => f.Subjects.Contains(Subject.Method(method)));
            Assert.Contains(Subject.Type(corpusCase.Facts[$"{group}Type"]!.GetValue<string>()), finding.Subjects);
            string why = corpusCase.Facts[$"{group}Form"]?.GetValue<string>() switch
            {
                "started-again" => $"timers that call {method}, which starts them again, hold them",
                "loop" => $"{method} awaits a periodic timer in a loop on each of them",
                "delay-loop" => $"{method} awaits a delay in a loop on each of them",
                _ => $"periodic timers that call {method} hold them",
            };
            CounterEvidence[] counters = [.. finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<CounterEvidence>()];
            CounterEvidence kept = Assert.Single(counters, c => c.Name == "objects-kept-alive-by-timers");

            // A stale address of a loop's task left on the stack of the thread that began it makes its object look used.
            Assert.InRange(kept.Value, count - 5, count);
            count = (int)kept.Value;
            Assert.Equal($"{count} objects that nothing in use references stay alive only because {why}.", finding.Message.Text);
            Assert.Equal(Math.Min(count, CounterEvidence.MaxObjects), kept.Objects!.Count);
            Assert.All(kept.Objects, o => Assert.Equal(corpusCase.Facts[$"{group}Type"]!.GetValue<string>(), o.Type));

            // Each object keeps at least itself, the smallest object of a 64-bit process, and nothing large.
            double bytes = Assert.Single(counters, c => c.Name == "bytes-kept-alive-by-timers").Value;
            Assert.InRange(bytes, count * 24.0, count * 4096.0);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Timers_that_the_program_can_still_stop_or_that_fire_once_are_ruled_out(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (corpusCase.Facts["periodicTimers"] is not { } periodic)
        {
            return;
        }

        AnalysisReport report = Analyze(corpusCase);

        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
        Assert.Equal(
            $"No periodic timers alone keep 100 objects of one type alive that nothing in use references and whose timers nothing in use can stop; {periodic.GetValue<int>():N0} periodic timers checked.",
            run.Message);
    }

    private static AnalysisReport Analyze(CorpusCase corpusCase) =>
        AnalysisRunner.CreateDefault().Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { RuleIds = new HashSet<string> { "DM0105" }, Dump = corpusCase.OpenOptions },
            TestContext.Current.CancellationToken);
}
