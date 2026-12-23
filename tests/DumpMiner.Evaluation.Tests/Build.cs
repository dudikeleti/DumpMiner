// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Evaluation;

namespace DumpMiner.Tests.Evaluation;

/// <summary>Builds labels and analysis reports with only the parts scoring reads.</summary>
internal static class Build
{
    public static CaseLabels Labels(
        string caseId,
        IReadOnlyList<LabelledFinding> expected,
        IReadOnlyList<LabelledFinding>? tolerated = null,
        string os = "linux",
        string targetFramework = "net11.0") =>
        new(
            LabelledCorpus.SchemaVersion,
            caseId,
            new ScenarioLabel(caseId.Split('.')[0], expected.Count == 0 ? "none" : expected[0].Problem),
            expected,
            tolerated ?? [],
            new DumpLabel("dump.dmp", os),
            new RuntimeLabel(targetFramework, null));

    public static LabelledFinding Expect(string problem, params Subject[] subjects) => new(problem, subjects);

    public static RuleRun Rule(string ruleId, string problem, RuleOutcome outcome = RuleOutcome.Found) => new()
    {
        RuleId = ruleId,
        Title = ruleId,
        Problem = problem,
        Cost = RuleCost.Stacks,
        HelpUri = new Uri($"https://example.invalid/{ruleId}"),
        Outcome = outcome,
        Message = null,
        FindingIds = [],
        EvidenceIds = [],
        Subjects = [],
    };

    public static Finding Finding(string id, string ruleId, string problem, params Subject[] subjects) => new()
    {
        Id = id,
        RuleId = ruleId,
        Problem = problem,
        Role = FindingRole.Cause,
        Severity = Severity.High,
        Confidence = Confidence.High,
        Message = new FindingMessage { Text = problem, Template = problem, Arguments = [] },
        Subjects = subjects,
        EvidenceIds = [],
        NotChecked = [],
    };

    public static AnalysisReport Report(
        IReadOnlyList<RuleRun> rules,
        IReadOnlyList<Finding> findings,
        AnalysisStatus status = AnalysisStatus.Complete,
        double totalMs = 10) => new()
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = Tool,
            Dump = new DumpSummary("dump.dmp", DumpOS.Linux, "X64", []),
            Status = status,
            Verdict = new Verdict { Kind = VerdictKind.NoFindings, Text = "No problem found.", FindingIds = [] },
            Findings = findings,
            Links = [],
            Evidence = new Dictionary<string, Evidence>(),
            Rules = rules,
            Timing = new AnalysisTiming
            {
                OpenMs = 1,
                FirstFindingMs = null,
                FirstVerdictMs = totalMs / 2,
                TotalMs = totalMs,
                RuleMs = rules.ToDictionary(r => r.RuleId, _ => 1.0),
            },
        };

    public static ExceptionEvidence Thrown(int thread) => new()
    {
        Title = "An exception",
        Thread = new ThreadRef { ManagedThreadId = thread, OSThreadId = 1 },
        Exception = new ExceptionDetail { Address = "0x2", Type = "System.NullReferenceException", HResult = 0, Frames = [], FrameCount = 0, FrameCountIsLowerBound = false, FaultingValue = null },
    };

    public static ToolInfo Tool { get; } = new() { Name = "DumpMiner", Version = "test" };
}
