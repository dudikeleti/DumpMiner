// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Diff;

namespace DumpMiner.Evaluation;

/// <summary>Compares the diff of a series case with its labels.</summary>
internal static class SeriesScorer
{
    public static SeriesResult Score(SeriesLabels labels, DiffReport report)
    {
        List<string> growing = [.. report.Types.Items.Where(t => t.Growing).Select(t => t.Type)];
        return Result(labels) with
        {
            Status = report.Status == DiffStatus.Complete ? AnalysisStatus.Complete : AnalysisStatus.Partial,
            Verdict = report.Verdict.Kind,
            GrowingTypes = growing,
            Expected =
            [
                .. labels.Grown.Select(grown =>
                {
                    int[] ranks = [.. grown.Subjects.Where(s => s.Kind == SubjectKind.Type).Select(s => growing.IndexOf(s.Id))];
                    bool found = ranks.Length > 0 && ranks.All(r => r >= 0);
                    return new GrowthResult { Problem = grown.Problem, Subjects = grown.Subjects, Rank = found ? ranks.Max() + 1 : null, Found = found };
                }),
            ],
        };
    }

    public static SeriesResult Failed(SeriesLabels labels, string error) => Result(labels) with { Status = AnalysisStatus.Failed, Error = error };

    public static SeriesEvaluation Summarize(IReadOnlyList<SeriesResult> results)
    {
        List<SeriesResult> compared = [.. results.Where(r => r.Status == AnalysisStatus.Complete)];
        List<SeriesResult> growth = [.. compared.Where(r => r.Problem != "none")];
        List<SeriesResult> traps = [.. compared.Where(r => r.Problem == "none")];
        return new SeriesEvaluation
        {
            Cases = results.Count,
            Compared = compared.Count,
            Partial = results.Count(r => r.Status == AnalysisStatus.Partial),
            Failed = results.Count(r => r.Status == AnalysisStatus.Failed),
            GrowthSeries = growth.Count,
            GrowthFound = growth.Count(r => r.Expected.Count > 0 && r.Expected.All(e => e.Found)),
            LabelledFirst = growth.Count(r => r.Expected.Count > 0 && r.Expected.All(e => e.Rank == 1)),
            TrapSeries = traps.Count,
            TrapsWithGrowth = traps.Count(r => r.GrowingTypes.Count > 0),
            Results = results,
        };
    }

    private static SeriesResult Result(SeriesLabels labels) => new()
    {
        Case = labels.Case,
        Series = labels.Series.Name,
        Problem = labels.Series.Problem,
        Os = labels.Dump.Os,
        TargetFramework = labels.Runtime.TargetFramework,
        Status = AnalysisStatus.Complete,
        Verdict = null,
        GrowingTypes = [],
        Expected = [],
        Error = null,
    };
}
