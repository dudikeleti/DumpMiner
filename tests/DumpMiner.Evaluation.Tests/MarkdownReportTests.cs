// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Evaluation;
using static DumpMiner.Tests.Evaluation.Build;

namespace DumpMiner.Tests.Evaluation;

public sealed class MarkdownReportTests
{
    [Fact]
    public void Tables_show_rates_with_counts_and_intervals()
    {
        string markdown = Render(
            Labels("deadlock.net11.0", [Expect("deadlock", Subject.Thread(4))]),
            Report([Rule("DM0010", "deadlock")], [Finding("F1", "DM0010", "deadlock", Subject.Thread(4))]));

        Assert.Contains("| DM0010 | deadlock | 1 | 100% (1/1; 21–100%) | 100% (1/1; 21–100%) | 1 | 0 | 0 | 0 | 0 | 0 |", markdown, StringComparison.Ordinal);
        Assert.Contains("## False positives\n\nNone.", markdown.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void Problem_without_a_rule_is_listed_as_missed_by_no_rule()
    {
        string markdown = Render(Labels("deadlock.net11.0", [Expect("deadlock", Subject.Thread(4))]), Report([], []));

        Assert.Contains("No rule ran.", markdown, StringComparison.Ordinal);
        Assert.Contains("| deadlock | **none** | n/a | 0% (0/1; 0–79%) | 0 | 0 | 1 | 0 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| deadlock.net11.0 | deadlock | thread 4 | no rule for this problem |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Cell_text_cannot_break_the_table()
    {
        var failed = new CaseResult
        {
            Case = "x.net11.0",
            Scenario = "x",
            Os = "linux",
            TargetFramework = "net11.0",
            Status = AnalysisStatus.Failed,
            Error = "bad | input\nsecond line",
            Findings = [],
            Expected = [],
            Rules = [],
            Crashes = [],
            FailedSearches = 0,
        };
        using var writer = new StringWriter();

        MarkdownReport.Write(Evaluator.Summarize([failed], [], Tool), writer);

        Assert.Contains("| x.net11.0 | bad \\| input second line |", writer.ToString(), StringComparison.Ordinal);
    }

    private static string Render(CaseLabels labels, AnalysisReport analysis)
    {
        using var writer = new StringWriter();
        MarkdownReport.Write(Evaluator.Summarize([CaseScorer.Score(labels, analysis)], [], Tool), writer);
        return writer.ToString();
    }
}
