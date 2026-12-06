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
        IReadOnlyList<OwnerChange> owners = report.Owners?.Items ?? [];
        var chains = new OwnerChains(owners);
        return Result(labels) with
        {
            Status = report.Status == DiffStatus.Complete ? AnalysisStatus.Complete : AnalysisStatus.Partial,
            Verdict = report.Verdict.Kind,
            GrowingTypes = growing,
            GrowingOwners = [.. chains.Tops.Select(o => OwnerChains.Describe(o.Root, o.Steps))],
            Expected =
            [
                .. labels.Grown.Select(grown =>
                {
                    int[] ranks = [.. grown.Subjects.Where(s => s.Kind == SubjectKind.Type).Select(s => growing.IndexOf(s.Id))];
                    bool found = ranks.Length > 0 && ranks.All(r => r >= 0);
                    int?[] ownerRanks = [.. grown.Subjects.Where(s => s.Kind == SubjectKind.Field).Select(s => OwnerRank(chains, owners, s.Id))];
                    return new GrowthResult
                    {
                        Problem = grown.Problem,
                        Subjects = grown.Subjects,
                        Rank = found ? ranks.Max() + 1 : null,
                        Found = found,
                        OwnerRank = ownerRanks.Length > 0 && ownerRanks.All(r => r is not null) ? ownerRanks.Max() : null,
                    };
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
            LabelledOwnerFirst = growth.Count(r => r.Expected.Count > 0 && r.Expected.All(e => e.OwnerRank == 1)),
            TrapSeries = traps.Count,
            TrapsWithGrowth = traps.Count(r => r.GrowingTypes.Count > 0 || r.GrowingOwners.Count > 0),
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
        GrowingOwners = [],
        Expected = [],
        Error = null,
    };

    // The best rank, from 1, of a chain with a growing owner whose path names the field: the static field that roots
    // it, or a field by which one step references the next, named as Namespace.Type.Field. Null when none does.
    private static int? OwnerRank(OwnerChains chains, IEnumerable<OwnerChange> owners, string field)
    {
        int[] ranks = [.. owners
            .Where(o => o.Growing && Names(o, field))
            .Select(o => chains.TopOf(o))
            .Select(top => chains.Tops.Index().Where(t => ReferenceEquals(t.Item, top)).Select(t => t.Index + 1).FirstOrDefault())
            .Where(rank => rank > 0)];
        return ranks.Length > 0 ? ranks.Min() : null;
    }

    private static bool Names(OwnerChange owner, string field) =>
        (owner.Root.Kind == RootKind.StaticField && owner.Root.Name == field)
        || Enumerable.Range(1, Math.Max(0, owner.Steps.Count - 1)).Any(i => owner.Steps[i].Field is { } name && $"{owner.Steps[i - 1].Type}.{name}" == field);
}
