// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Evaluation;

/// <summary>Analyses every case of a labelled corpus and scores the findings against the labels.</summary>
public static class Evaluator
{
    /// <summary>Analyses each case with <paramref name="analyze"/> and builds the evaluation report.</summary>
    /// <param name="cases">The corpus, as <see cref="LabelledCorpus.Read"/> returns it.</param>
    /// <param name="analyze">Analyses one dump. An exception fails only that case.</param>
    /// <param name="tool">The tool to name in the report.</param>
    /// <param name="cancellationToken">Stops before the next case.</param>
    public static EvaluationReport Evaluate(
        IReadOnlyList<CorpusCase> cases,
        Func<CorpusCase, CancellationToken, AnalysisReport> analyze,
        ToolInfo tool,
        CancellationToken cancellationToken = default)
    {
        var results = new List<CaseResult>(cases.Count);
        var timings = new List<CaseTiming>(cases.Count);
        foreach (var corpusCase in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (result, timing) = EvaluateCase(corpusCase, analyze, cancellationToken);
            results.Add(result);
            if (timing is not null)
            {
                timings.Add(timing);
            }
        }

        return Summarize(results, timings, tool);
    }

    internal static EvaluationReport Summarize(IReadOnlyList<CaseResult> results, IReadOnlyList<CaseTiming> timings, ToolInfo tool)
    {
        var analyzed = results.Where(r => r.Error is null).ToList();
        var problems = Problems(analyzed);
        return new EvaluationReport
        {
            SchemaVersion = EvaluationReport.CurrentSchemaVersion,
            Tool = tool,
            Corpus = new CorpusSummary
            {
                Cases = results.Count,
                Analyzed = analyzed.Count,
                Failed = results.Count - analyzed.Count,
                OperatingSystems = [.. results.Select(r => r.Os).Distinct().Order(StringComparer.Ordinal)],
                TargetFrameworks = [.. results.Select(r => r.TargetFramework).Distinct().Order(StringComparer.Ordinal)],
            },
            Overall = new Accuracy(Counts.Sum(problems.Select(p => p.Accuracy.Counts))),
            Rules = Rules(analyzed),
            Problems = problems,
            Cases = results,
            Timing = new EvaluationTiming
            {
                FirstVerdictMs = Distribution.Of(timings.Select(t => t.Timing.FirstVerdictMs).OfType<double>()),
                TotalMs = Distribution.Of(timings.Select(t => t.Timing.TotalMs)),
                Cases = timings,
            },
        };
    }

    private static (CaseResult Result, CaseTiming? Timing) EvaluateCase(
        CorpusCase corpusCase,
        Func<CorpusCase, CancellationToken, AnalysisReport> analyze,
        CancellationToken cancellationToken)
    {
        AnalysisReport report;
        try
        {
            report = analyze(corpusCase, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // One unreadable dump must not stop the evaluation of the rest; the case reports the error.
            return (CaseScorer.Failed(corpusCase.Labels, $"{ex.GetType().Name}: {ex.Message}"), null);
        }

        if (report.Status == AnalysisStatus.Failed)
        {
            return (CaseScorer.Failed(corpusCase.Labels, report.Verdict.Text), null);
        }

        var timing = new CaseTiming
        {
            Case = corpusCase.Labels.Case,
            DumpBytes = new FileInfo(corpusCase.DumpPath).Length,
            Timing = report.Timing,
        };
        return (CaseScorer.Score(corpusCase.Labels, report), timing);
    }

    private static List<RuleAccuracy> Rules(List<CaseResult> analyzed) =>
    [
        .. analyzed
            .SelectMany(c => c.Rules.Select(r => (Case: c, Rule: r)))
            .GroupBy(x => x.Rule.RuleId, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var applied = g.Where(x => CaseScorer.Applies(x.Rule.Outcome)).ToList();
                return new RuleAccuracy
                {
                    RuleId = g.Key,
                    Problem = g.First().Rule.Problem,
                    Cases = applied.Count,
                    NotApplicable = g.Count() - applied.Count,
                    Inconclusive = g.Count(x => x.Rule.Outcome == RuleOutcome.Inconclusive),
                    Accuracy = new Accuracy(Counts.Sum(applied.Select(x => x.Rule.Counts))),
                    Slices =
                    [
                        .. applied
                            .GroupBy(x => (x.Case.Os, x.Case.TargetFramework))
                            .OrderBy(s => s.Key.Os, StringComparer.Ordinal)
                            .ThenBy(s => s.Key.TargetFramework, StringComparer.Ordinal)
                            .Select(s => new SliceAccuracy
                            {
                                Os = s.Key.Os,
                                TargetFramework = s.Key.TargetFramework,
                                Cases = s.Count(),
                                Accuracy = new Accuracy(Counts.Sum(s.Select(x => x.Rule.Counts))),
                            }),
                    ],
                };
            }),
    ];

    /// <summary>
    /// Problems that are expected somewhere, reported by a finding, or declared by a rule. A problem that is only
    /// tolerated and never reported is left out: there is nothing to measure.
    /// </summary>
    private static List<ProblemAccuracy> Problems(List<CaseResult> analyzed)
    {
        var expected = analyzed.SelectMany(c => c.Expected).ToList();
        var findings = analyzed.SelectMany(c => c.Findings).ToList();
        var rules = analyzed.SelectMany(c => c.Rules).ToList();
        return
        [
            .. expected.Select(e => e.Problem)
                .Concat(findings.Select(f => f.Problem))
                .Concat(rules.Select(r => r.Problem))
                .Distinct()
                .Order(StringComparer.Ordinal)
                .Select(problem =>
                {
                    var own = findings.Where(f => f.Problem == problem).ToList();
                    var expectedHere = expected.Where(e => e.Problem == problem).ToList();
                    int found = expectedHere.Count(e => e.FoundBy.Count > 0);
                    int hits = own.Count(f => f.Verdict == FindingVerdict.Hit);
                    return new ProblemAccuracy
                    {
                        Problem = problem,
                        Rules = [.. rules.Where(r => r.Problem == problem).Select(r => r.RuleId).Distinct().Order(StringComparer.Ordinal)],
                        Accuracy = new Accuracy(new Counts
                        {
                            TruePositives = found,
                            FalseNegatives = expectedHere.Count - found,
                            FalsePositives = own.Count(f => f.Verdict is FindingVerdict.WrongSubjects or FindingVerdict.Unexpected),
                            Tolerated = own.Count(f => f.Verdict == FindingVerdict.Tolerated),

                            // A second rule finding the same expected finding adds nothing at this level.
                            Duplicates = own.Count(f => f.Verdict == FindingVerdict.Duplicate) + hits - found,
                            RuledOutWrongly = analyzed.Sum(c => c.Expected.Count(e =>
                                e.Problem == problem && e.FoundBy.Count == 0 &&
                                c.Rules.Any(r => r.Problem == problem && r.Outcome == RuleOutcome.RuledOut))),
                            Failures = rules.Where(r => r.Problem == problem).Sum(r => r.Counts.Failures),
                        }),
                    };
                }),
        ];
    }
}
