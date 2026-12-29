// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Evaluation;

/// <summary>Compares the analysis report of one dump with the dump's labels.</summary>
internal static class CaseScorer
{
    public static CaseResult Score(CaseLabels labels, AnalysisReport report)
    {
        // (rule, index of the label) pairs: each rule scores each label at most once.
        var hits = new HashSet<(string RuleId, int Expected)>();
        var toleratedHits = new HashSet<(string RuleId, int Tolerated)>();
        var findings = new List<ScoredFinding>(report.Findings.Count);
        foreach (var finding in report.Findings)
        {
            findings.Add(new ScoredFinding
            {
                FindingId = finding.Id,
                RuleId = finding.RuleId,
                Problem = finding.Problem,
                Subjects = finding.Subjects,
                Verdict = Judge(finding, labels, hits, toleratedHits),
            });
        }

        // A rule that cites an earlier rule's finding instead of repeating it finds the labels of its problem that
        // the cited finding names.
        var byId = report.Findings.ToDictionary(static f => f.Id, StringComparer.Ordinal);
        foreach (RuleRun run in report.Rules.Where(static r => r.Outcome == RuleOutcome.Found))
        {
            foreach (Finding cited in run.FindingIds.Select(id => byId.GetValueOrDefault(id)).OfType<Finding>().Where(f => f.RuleId != run.RuleId))
            {
                Credit(labels.Expected, run, cited, hits);
                Credit(labels.Tolerated, run, cited, toleratedHits);
            }
        }

        var applicable = report.Rules.Where(r => Applies(r.Outcome)).ToList();
        var expected = labels.Expected.Select((e, i) =>
        {
            var foundBy = hits.Where(h => h.Expected == i).Select(h => h.RuleId).Order(StringComparer.Ordinal).ToList();
            return new ExpectedResult
            {
                Problem = e.Problem,
                Subjects = e.Subjects,
                FoundBy = foundBy,
                MissedBy = [.. applicable.Where(r => r.Problem == e.Problem && !foundBy.Contains(r.RuleId)).Select(r => r.RuleId)],
            };
        }).ToList();

        return new CaseResult
        {
            Case = labels.Case,
            Scenario = labels.Scenario.Name,
            Os = labels.Dump.Os,
            TargetFramework = labels.Runtime.TargetFramework,
            Status = report.Status,
            Error = null,
            Findings = findings,
            Expected = expected,
            Rules = [.. report.Rules.Select(r => new RuleCaseResult
            {
                RuleId = r.RuleId,
                Problem = r.Problem,
                Outcome = r.Outcome,
                Counts = Applies(r.Outcome) ? CountRule(r, labels, findings, hits, toleratedHits) : new Counts(),
            })],
            Crashes = CrashScorer.Score(labels, report),
            FailedSearches = (int)report.Evidence.Values.OfType<CounterEvidence>().Where(static e => e.Name == CounterEvidence.FailedSearches).Sum(static e => e.Value),
        };
    }

    public static CaseResult Failed(CaseLabels labels, string error) => new()
    {
        Case = labels.Case,
        Scenario = labels.Scenario.Name,
        Os = labels.Dump.Os,
        TargetFramework = labels.Runtime.TargetFramework,
        Status = AnalysisStatus.Failed,
        Error = error,
        Findings = [],
        Expected = [],
        Rules = [],
        Crashes = [],
        FailedSearches = 0,
    };

    /// <summary>
    /// Whether a rule's run on a dump is scored: the rule decided, failed or was cancelled. A rule that does not apply,
    /// could not decide or was not selected says nothing about the dump, and neither does an outcome this version does
    /// not know.
    /// </summary>
    public static bool Applies(RuleOutcome outcome) =>
        outcome is RuleOutcome.Found or RuleOutcome.RuledOut or RuleOutcome.Failed or RuleOutcome.Cancelled;

    private static FindingVerdict Judge(
        Finding finding, CaseLabels labels, HashSet<(string RuleId, int Expected)> hits, HashSet<(string RuleId, int Tolerated)> toleratedHits)
    {
        bool matchesExpected = false;
        for (int i = 0; i < labels.Expected.Count; i++)
        {
            if (labels.Expected[i].IsMatchedBy(finding))
            {
                matchesExpected = true;
                if (hits.Add((finding.RuleId, i)))
                {
                    return FindingVerdict.Hit;
                }
            }
        }

        if (matchesExpected)
        {
            return FindingVerdict.Duplicate;
        }

        bool tolerated = false;
        for (int i = 0; i < labels.Tolerated.Count; i++)
        {
            if (labels.Tolerated[i].IsMatchedBy(finding))
            {
                tolerated = true;
                toleratedHits.Add((finding.RuleId, i));
            }
        }

        if (tolerated)
        {
            return FindingVerdict.Tolerated;
        }

        return labels.Expected.Concat(labels.Tolerated).Any(l => l.Problem == finding.Problem)
            ? FindingVerdict.WrongSubjects
            : FindingVerdict.Unexpected;
    }

    private static void Credit(IReadOnlyList<LabelledFinding> labels, RuleRun run, Finding cited, HashSet<(string RuleId, int Label)> credited)
    {
        for (int i = 0; i < labels.Count; i++)
        {
            if (labels[i].Problem == run.Problem && labels[i].IsNamedBy(cited))
            {
                credited.Add((run.RuleId, i));
            }
        }
    }

    private static Counts CountRule(
        RuleRun rule,
        CaseLabels labels,
        List<ScoredFinding> findings,
        HashSet<(string RuleId, int Expected)> hits,
        HashSet<(string RuleId, int Tolerated)> toleratedHits)
    {
        int truePositives = hits.Count(h => h.RuleId == rule.RuleId);
        int falseNegatives = Missed(labels.Expected, rule, hits);
        int toleratedFound = toleratedHits.Count(h => h.RuleId == rule.RuleId);
        int toleratedMissed = Missed(labels.Tolerated, rule, toleratedHits);
        var own = findings.Where(f => f.RuleId == rule.RuleId).ToList();
        return new Counts
        {
            TruePositives = truePositives,
            FalseNegatives = falseNegatives,
            FalsePositives = own.Count(f => f.Verdict is FindingVerdict.WrongSubjects or FindingVerdict.Unexpected),
            Tolerated = own.Count(f => f.Verdict == FindingVerdict.Tolerated),
            Duplicates = own.Count(f => f.Verdict == FindingVerdict.Duplicate),
            ToleratedLabelsFound = toleratedFound,
            ToleratedLabelsMissed = toleratedMissed,
            RuledOutWrongly = rule.Outcome == RuleOutcome.RuledOut ? falseNegatives + toleratedMissed : 0,
            Failures = rule.Outcome is RuleOutcome.Failed or RuleOutcome.Cancelled ? 1 : 0,
        };
    }

    /// <summary>
    /// Labels of the rule's problem that no rule found. Rules of one problem look for different causes of it, such as a
    /// collection that only grows and a cache without a size limit, so a label that another of them found is not a miss of this one.
    /// </summary>
    private static int Missed(IReadOnlyList<LabelledFinding> labels, RuleRun rule, HashSet<(string RuleId, int Label)> found)
    {
        int missed = 0;
        for (int i = 0; i < labels.Count; i++)
        {
            if (labels[i].Problem == rule.Problem && !found.Any(h => h.Label == i))
            {
                missed++;
            }
        }

        return missed;
    }
}
