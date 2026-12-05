// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using AnalysisSubject = DumpMiner.Analysis.Subject;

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

        var report = AnalysisRunner.CreateDefault().Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { Dump = corpusCase.OpenOptions },
            TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        Assert.All(report.Rules, r => Assert.True(
            r.Outcome is RuleOutcome.Found or RuleOutcome.RuledOut || (r is { RuleId: "DM0007", Outcome: RuleOutcome.NotApplicable } && corpusCase.IsNetFramework),
            $"{r.RuleId}: {r.Outcome} {r.Message}"));
        Assert.NotNull(report.Timing.FirstVerdictMs);
        string json = JsonSerializer.Serialize(report, AnalysisJsonContext.Default.AnalysisReport);
        Assert.Equal(json, JsonSerializer.Serialize(JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.AnalysisReport), AnalysisJsonContext.Default.AnalysisReport));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void DM0001_reports_only_labelled_exceptions(string id)
    {
        var corpusCase = CorpusCase.Load(id);

        var report = AnalysisRunner.CreateDefault().Analyze(
            corpusCase.DumpPath,
            new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0001" } },
            TestContext.Current.CancellationToken);

        RuleRun run = Assert.Single(report.Rules);
        var expected = corpusCase.Expected.Where(f => f.Problem == "exception-in-flight").ToList();
        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => f.Problem == "exception-in-flight").ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsCoveredBy(finding)));
        Assert.All(expected, label => Assert.Contains(report.Findings, label.IsCoveredBy));
        Assert.Equal(report.Findings.Count == 0 ? RuleOutcome.RuledOut : RuleOutcome.Found, run.Outcome);
        if (report.Findings.Count == 0)
        {
            Assert.Equal(VerdictKind.NoFindings, report.Verdict.Kind);
        }

        if (corpusCase.Scenario != "unhandled-exception")
        {
            return;
        }

        // The crash dump is written while the exception unwinds, so it is in flight whatever the labels tolerate.
        var facts = corpusCase.Facts;
        Finding crash = Assert.Single(report.Findings);
        Assert.Equal(
            [
                AnalysisSubject.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()),
                AnalysisSubject.Type(facts["exceptionType"]!.GetValue<string>()),
                AnalysisSubject.Method(facts["throwingMethod"]!.GetValue<string>()),
            ],
            crash.Subjects);
        var exception = Assert.IsType<ExceptionEvidence>(report.Evidence[crash.EvidenceIds[0]]);
        Assert.Equal(facts["exceptionType"]!.GetValue<string>(), exception.Exception.Type);
        Assert.IsType<ThreadGroupEvidence>(report.Evidence[crash.EvidenceIds[1]]);
        Assert.Equal(VerdictKind.Inconclusive, report.Verdict.Kind);
        Assert.Equal([crash.Id], report.Verdict.FindingIds);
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
