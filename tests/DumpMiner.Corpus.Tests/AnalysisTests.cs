// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Corpus;

/// <summary>Runs the full analysis on every corpus dump and checks the built-in rules against the labels.</summary>
public sealed class AnalysisTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Analysis_completes_and_the_report_round_trips(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        var report = AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        Assert.All(report.Rules, r => Assert.True(r.Outcome is RuleOutcome.Found or RuleOutcome.RuledOut, $"{r.RuleId}: {r.Outcome} {r.Message}"));
        Assert.NotNull(report.Timing.FirstVerdictMs);
        string json = JsonSerializer.Serialize(report, AnalysisJsonContext.Default.AnalysisReport);
        Assert.Equal(json, JsonSerializer.Serialize(JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.AnalysisReport), AnalysisJsonContext.Default.AnalysisReport));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void DM0001_reports_the_labelled_exception_and_nothing_else(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        var report = AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { RuleIds = new HashSet<string> { "DM0001" } }, TestContext.Current.CancellationToken);

        RuleRun run = Assert.Single(report.Rules);
        if (corpusCase.Scenario != "unhandled-exception")
        {
            Assert.Equal(RuleOutcome.RuledOut, run.Outcome);
            Assert.Empty(report.Findings);
            Assert.Equal(VerdictKind.NoFindings, report.Verdict.Kind);
            return;
        }

        var facts = corpusCase.Facts;
        Finding finding = Assert.Single(report.Findings);
        Assert.Equal(RuleOutcome.Found, run.Outcome);
        Assert.Equal(
            [
                Subject.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()),
                Subject.Type(facts["exceptionType"]!.GetValue<string>()),
                Subject.Method(facts["throwingMethod"]!.GetValue<string>()),
            ],
            finding.Subjects);
        var exception = Assert.IsType<ExceptionEvidence>(report.Evidence[finding.EvidenceIds[0]]);
        Assert.Equal(facts["exceptionType"]!.GetValue<string>(), exception.Exception.Type);
        Assert.IsType<ThreadGroupEvidence>(report.Evidence[finding.EvidenceIds[1]]);
        Assert.Equal(VerdictKind.Inconclusive, report.Verdict.Kind);
        Assert.Equal([finding.Id], report.Verdict.FindingIds);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_damaged_dump_is_reported_as_invalid_data(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        string damaged = Path.GetTempFileName();
        try
        {
            byte[] header = new byte[64];
            using (FileStream dump = File.OpenRead(corpusCase.DumpPath))
            {
                dump.ReadExactly(header);
            }

            byte[] noise = new byte[1 << 20];
            new Random(42).NextBytes(noise);
            File.WriteAllBytes(damaged, [.. header, .. noise]);

            Assert.Throws<InvalidDataException>(() => DumpSession.Open(damaged, cancellationToken: TestContext.Current.CancellationToken).Dispose());
        }
        finally
        {
            File.Delete(damaged);
        }
    }
}
