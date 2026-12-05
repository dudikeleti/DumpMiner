// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Reporting;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownReportWriterTests
{
    [Fact]
    public void Shows_the_verdict_every_finding_and_every_rule()
    {
        string markdown = Write(SampleReport.Create());

        Assert.Contains("Threads 4 and 5 are deadlocked on two Shop.Account locks.", markdown, StringComparison.Ordinal);
        Assert.Contains("### F1. ", markdown, StringComparison.Ordinal);
        Assert.Contains("### F2. ", markdown, StringComparison.Ordinal);
        Assert.Contains("It contributes to F1.", markdown, StringComparison.Ordinal);
        Assert.Equal(8, markdown.Split('\n').Count(l => l.StartsWith("| [DM900", StringComparison.Ordinal)));
        Assert.Contains("| inconclusive | The dump lacks the contents of some objects. |", markdown, StringComparison.Ordinal);
        Assert.Contains("- Runtime: .NET 11.0.0, opened; managed heap 1,048,576 bytes, all of it in the dump", markdown, StringComparison.Ordinal);
        Assert.Contains("| ruled out | The finalizer thread is idle. |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Renders_every_evidence_kind()
    {
        string markdown = Write(SampleReport.Create());

        Assert.Contains("Threads: 4 (OS 0x4d2), 5 (OS 0x4d3).", markdown, StringComparison.Ordinal);
        Assert.Contains("   ... at least 4093 more frames", markdown, StringComparison.Ordinal);
        Assert.Contains("| Shop.Account at 0x7f1000 | sync block | 4 (OS 0x4d2) | 5 (OS 0x4d3) |", markdown, StringComparison.Ordinal);
        Assert.Contains("._items -> System.Byte[] at 0x7f4000", markdown, StringComparison.Ordinal);
        Assert.Contains("retained-bytes: 67,108,864 bytes", markdown, StringComparison.Ordinal);
        Assert.Contains("| large object heap | 67,108,864 |", markdown, StringComparison.Ordinal);
        Assert.Contains("Inner: System.OutOfMemoryException: (no message) (HRESULT 0x8007000e)", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Evidence_cited_twice_is_shown_once()
    {
        AnalysisReport sample = SampleReport.Create();
        AnalysisReport report = sample with { Findings = [sample.Findings[0], sample.Findings[1] with { EvidenceIds = ["E1"] }] };

        string markdown = Write(report);

        Assert.Single(markdown.Split('\n'), l => l.StartsWith("Threads: ", StringComparison.Ordinal));
        Assert.Contains("**E1.** 2 threads blocked in Monitor.Enter: shown under F1.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Dump_text_cannot_inject_markdown()
    {
        AnalysisReport sample = SampleReport.Create();
        var exception = (ExceptionEvidence)sample.Evidence["E6"];
        AnalysisReport report = sample with
        {
            Verdict = sample.Verdict with { Text = "List<int> | *bold* [link](x)" },
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence)
            {
                ["E6"] = exception with { Exception = exception.Exception with { Message = "```\n# not a heading" } },
            },
        };

        string markdown = Write(report);

        Assert.Contains("List\\<int\\> \\| \\*bold\\* \\[link\\](x)", markdown, StringComparison.Ordinal);
        Assert.Contains("````text\nSystem.InvalidOperationException: ```\n# not a heading (HRESULT 0x80131509)", markdown, StringComparison.Ordinal);
    }

    private static string Write(AnalysisReport report)
    {
        using var writer = new StringWriter();
        MarkdownReportWriter.Write(report, writer);
        return writer.ToString().ReplaceLineEndings("\n");
    }
}
