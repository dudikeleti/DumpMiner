// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Evaluation;

/// <summary>Compares what an analysis says was null or zero in each crash of a dump with the labels.</summary>
internal static class CrashScorer
{
    private const string UnknownIndex = "[?]";

    public static IReadOnlyList<CrashResult> Score(CaseLabels labels, AnalysisReport report)
    {
        Dictionary<int, FaultingValue?> values = report.Evidence.Values.OfType<ExceptionEvidence>()
            .Where(static e => e.Thread is not null)
            .GroupBy(static e => e.Thread!.ManagedThreadId)
            .ToDictionary(static g => g.Key, static g => g.First().Exception.FaultingValue);
        IReadOnlyDictionary<int, ValueComparisonEvidence> compared = ByThread<ValueComparisonEvidence>(report);
        IReadOnlyDictionary<int, MemberUsageEvidence> used = ByThread<MemberUsageEvidence>(report);
        return [.. (labels.Facts?.Crashes ?? []).Select(c => Score(c, values.GetValueOrDefault(c.Thread.ManagedThreadId)) with
        {
            Comparison = c.Comparison is { } comparison ? ComparisonScorer.Score(comparison, compared.GetValueOrDefault(c.Thread.ManagedThreadId)) : null,
            Usage = c.Usages is { } usages ? UsageScorer.Score(c, usages, used.GetValueOrDefault(c.Thread.ManagedThreadId)?.Usage) : null,
        })];
    }

    /// <summary>The evidence of a kind that the findings of a report have for each thread's exception, by the thread's managed ID.</summary>
    public static IReadOnlyDictionary<int, T> ByThread<T>(AnalysisReport report)
        where T : Evidence
    {
        Dictionary<int, T> all = [];
        foreach (Finding finding in report.Findings)
        {
            List<Evidence> evidence = [.. finding.EvidenceIds.Select(id => report.Evidence[id])];
            if (evidence.OfType<T>().FirstOrDefault() is { } found)
            {
                foreach (ThreadRef thread in evidence.OfType<ExceptionEvidence>().Select(static e => e.Thread).OfType<ThreadRef>())
                {
                    all[thread.ManagedThreadId] = found;
                }
            }
        }

        return all;
    }

    public static CrashResult Score(CrashLabel label, FaultingValue? value)
    {
        IReadOnlyList<ValueSource> named = value?.Sources ?? [];
        var places = named.Select(n => (Named: n, Match: label.Sources.Select(s => Compare(n, s, label)).DefaultIfEmpty(Likeness.Other).Max())).ToList();
        bool wrong = value is not null && (label.IsTrap || AnalysisJsonContext.Wire(value.Missing) != label.Value || places.Exists(static p => p.Match == Likeness.Other)
            || (label.Expression is { } computed && value.Expression != computed));
        return new CrashResult
        {
            Program = label.Program,
            HeldOut = label.HeldOut,
            Trap = label.IsTrap,
            Verdict = value is null ? CrashVerdict.Silent
                : wrong ? CrashVerdict.Wrong
                : label.Expression is not null || label.Sources.Any(s => s.Key && IsNamed(s)) ? CrashVerdict.Right
                : CrashVerdict.Incomplete,
            OriginFound = value is not null && !wrong && (label.Sources is not [.., var origin] || IsNamed(origin)),
            Expression = value?.Expression,
            Named = [.. named.Select(Text)],
            Unexpected = [.. places.Where(static p => p.Match == Likeness.Other).Select(static p => Text(p.Named))],
            Comparison = null,
            Usage = null,
        };

        bool IsNamed(CrashSourceLabel source) => named.Any(n => Compare(n, source, label) == Likeness.Same);
    }

    /// <summary>The crashes of all analysed cases together; null when they have none.</summary>
    public static FaultingValueEvaluation? Summarize(IReadOnlyList<CaseResult> analyzed)
    {
        List<CaseResult> labelled = [.. analyzed.Where(static c => c.Crashes.Count > 0)];
        return labelled.Count == 0 ? null : new FaultingValueEvaluation
        {
            Development = Accuracy(labelled, heldOut: false),
            HeldOut = Accuracy(labelled, heldOut: true),
            Slices =
            [
                .. Slices(labelled).Select(static g => new FaultingValueSlice
                {
                    Scenario = g.Key.Scenario,
                    Os = g.Key.Os,
                    TargetFramework = g.Key.TargetFramework,
                    Development = Accuracy(g, heldOut: false),
                    HeldOut = Accuracy(g, heldOut: true),
                }),
            ],
        };
    }

    /// <summary>The cases of each scenario, operating system and target framework, ordered by these.</summary>
    public static IEnumerable<IGrouping<(string Scenario, string Os, string TargetFramework), CaseResult>> Slices(IEnumerable<CaseResult> cases) => cases
        .GroupBy(static c => (c.Scenario, c.Os, c.TargetFramework))
        .OrderBy(static g => g.Key.Scenario, StringComparer.Ordinal)
        .ThenBy(static g => g.Key.Os, StringComparer.Ordinal)
        .ThenBy(static g => g.Key.TargetFramework, StringComparer.Ordinal);

    private static FaultingValueAccuracy Accuracy(IEnumerable<CaseResult> cases, bool heldOut)
    {
        List<CrashResult> all = [.. cases.SelectMany(static c => c.Crashes).Where(c => c.HeldOut == heldOut)];
        List<CrashResult> crashes = [.. all.Where(static c => !c.Trap)];
        return new FaultingValueAccuracy
        {
            Crashes = crashes.Count,
            Traps = all.Count - crashes.Count,
            Right = crashes.Count(static c => c.Verdict == CrashVerdict.Right),
            Incomplete = crashes.Count(static c => c.Verdict == CrashVerdict.Incomplete),
            Wrong = all.Count(static c => c.Verdict == CrashVerdict.Wrong),
            Silent = crashes.Count(static c => c.Verdict == CrashVerdict.Silent),
            Origins = crashes.Count(static c => c.OriginFound),
        };
    }

    // Two names of a place are one: a property and the field behind it, or a method and the caller it is compiled into.
    private static Likeness Compare(ValueSource named, CrashSourceLabel label, CrashLabel crash)
    {
        Likeness best = (label.OrAs ?? []).Select(o => Compare(named, o, crash)).DefaultIfEmpty(Likeness.Other).Max();
        if (best == Likeness.Other && IsGetterOf(named, label))
        {
            return Likeness.LessExact;
        }

        if (AnalysisJsonContext.Wire(named.Kind) != label.Kind || (label.Method is { } method && named.Method != method && named.Method != crash.InlinedInto))
        {
            return best;
        }

        bool same = named.Name == label.Name || (named.Property is { } property && string.Concat(named.Name.AsSpan(0, named.Name.LastIndexOf('.') + 1), property) == label.Name);
        return same ? Likeness.Same : IsElementOf(named, label) && best == Likeness.Other ? Likeness.LessExact : best;
    }

    // Whether it is a getter, whose code the analysis did not read, that only returns the labelled field or an element of
    // the labelled collection.
    private static bool IsGetterOf(ValueSource named, CrashSourceLabel label) => named.Kind == ValueSourceKind.Return
        && (label.ReadBy?.Contains(named.Name) == true
            || (label.Kind == "element" && named.Name.StartsWith("System.Collections.", StringComparison.Ordinal)
                && (named.Name.EndsWith(".get_Item", StringComparison.Ordinal) || named.Name.EndsWith(".get_Current", StringComparison.Ordinal))));

    // Whether it is an element of the labelled collection, without saying which, or with only some of the indexes of an array
    // of several dimensions.
    private static bool IsElementOf(ValueSource named, CrashSourceLabel label) => named.Kind == ValueSourceKind.Element
        && label.Name.LastIndexOf('[') is > 0 and var index && named.Name.StartsWith(label.Name[..(index + 1)], StringComparison.Ordinal)
        && (named.Name.AsSpan(index).SequenceEqual(UnknownIndex) || AreSome(named.Name[(index + 1)..].Split(", "), label.Name[(index + 1)..].Split(", ")));

    private static bool AreSome(string[] named, string[] labelled) =>
        named.Length == labelled.Length && named.Zip(labelled).All(static i => i.First == i.Second || i.First.TrimEnd(']') == "?");

    private static string Text(ValueSource source) => source.Method is { } method ? $"{AnalysisJsonContext.Wire(source.Kind)} {source.Name} of {method}" : $"{AnalysisJsonContext.Wire(source.Kind)} {source.Name}";

    private enum Likeness
    {
        Other,
        LessExact,
        Same,
    }
}
