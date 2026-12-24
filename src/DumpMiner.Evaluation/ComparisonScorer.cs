// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;

namespace DumpMiner.Evaluation;

/// <summary>Checks what an analysis says of the objects that a missing value was compared with, against what the living process counted.</summary>
internal static class ComparisonScorer
{
    /// <summary>What the findings of a report compared the value of each thread's exception with, by the thread's managed ID.</summary>
    public static IReadOnlyDictionary<int, ValueComparisonEvidence> ByThread(AnalysisReport report)
    {
        Dictionary<int, ValueComparisonEvidence> compared = [];
        foreach (Finding finding in report.Findings)
        {
            List<Evidence> evidence = [.. finding.EvidenceIds.Select(id => report.Evidence[id])];
            if (evidence.OfType<ValueComparisonEvidence>().FirstOrDefault() is { } comparison)
            {
                foreach (ThreadRef thread in evidence.OfType<ExceptionEvidence>().Select(static e => e.Thread).OfType<ThreadRef>())
                {
                    compared[thread.ManagedThreadId] = comparison;
                }
            }
        }

        return compared;
    }

    public static ComparisonResult Score(ComparisonLabel label, ValueComparisonEvidence? said)
    {
        bool trap = label.Objects == 0;
        List<string> mistakes = [];
        List<string> found = [];
        bool wider = said?.Compared == ComparedGroup.DerivedTypes;
        if (trap && said is not null)
        {
            mistakes.Add("There is nothing to compare.");
        }
        else if (said is not null)
        {
            Check("objects", wider ? label.ObjectsWithField : label.Objects, said.Count);
            Check("objects without the value", wider ? label.MissingWithField : label.Missing, said.CountMissing);
            if (said.CountNotRead > 0)
            {
                mistakes.Add(string.Create(CultureInfo.InvariantCulture, $"The field of {said.CountNotRead} objects was not read."));
            }

            if ((said.Compared == ComparedGroup.Elements) != label.Elements || (label.Type is { } type && !wider && said.Type != type))
            {
                mistakes.Add($"It compared with {AnalysisJsonContext.Wire(said.Compared)} of {said.Type}.");
            }

            foreach (SharedTrait trait in said.Traits)
            {
                string name = $"{AnalysisJsonContext.Wire(trait.Kind)} {trait.Field}";
                if (label.Traits.FirstOrDefault(t => Text(t) == name) is not { } labelled)
                {
                    mistakes.Add($"They do not share {name}.");
                }
                else if (wider || (labelled.Shared, labelled.Others) == (trait.Count, trait.CountOfOthers))
                {
                    found.Add(name);
                }
                else
                {
                    mistakes.Add(string.Create(CultureInfo.InvariantCulture, $"{name} is shared by {labelled.Shared} and {labelled.Others} others, not by {trait.Count} and {trait.CountOfOthers}."));
                }
            }
        }

        return new ComparisonResult
        {
            Trap = trap,
            Verdict = said is null ? ComparisonVerdict.Silent
                : mistakes.Count > 0 ? ComparisonVerdict.Wrong
                : wider || found.Count < label.Traits.Count ? ComparisonVerdict.Incomplete
                : ComparisonVerdict.Right,
            Traits = [.. label.Traits.Select(Text)],
            Found = found,
            Mistakes = mistakes,
        };

        void Check(string what, long expected, long actual)
        {
            if (expected != actual)
            {
                mistakes.Add(string.Create(CultureInfo.InvariantCulture, $"There are {expected} {what}, not {actual}."));
            }
        }
    }

    /// <summary>The comparisons of all analysed cases together; null when they label none.</summary>
    public static ComparisonEvaluation? Summarize(IReadOnlyList<CaseResult> analyzed)
    {
        List<CaseResult> labelled = [.. analyzed.Where(static c => c.Crashes.Any(static r => r.Comparison is not null))];
        return labelled.Count == 0 ? null : new ComparisonEvaluation
        {
            Development = Accuracy(labelled, heldOut: false),
            HeldOut = Accuracy(labelled, heldOut: true),
            Slices =
            [
                .. CrashScorer.Slices(labelled).Select(static g => new ComparisonSlice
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

    private static ComparisonAccuracy Accuracy(IEnumerable<CaseResult> cases, bool heldOut)
    {
        List<CrashResult> all = [.. cases.SelectMany(static c => c.Crashes).Where(c => c.HeldOut == heldOut && c.Comparison is not null)];
        List<ComparisonResult> compared = [.. all.Select(static c => c.Comparison!)];
        List<ComparisonResult> crashes = [.. compared.Where(static c => !c.Trap)];
        List<ComparisonResult> known = [.. all.Where(static c => c.OriginFound).Select(static c => c.Comparison!)];
        return new ComparisonAccuracy
        {
            Crashes = crashes.Count,
            Traps = compared.Count - crashes.Count,
            Right = crashes.Count(static c => c.Verdict == ComparisonVerdict.Right),
            Incomplete = crashes.Count(static c => c.Verdict == ComparisonVerdict.Incomplete),
            Wrong = compared.Count(static c => c.Verdict == ComparisonVerdict.Wrong),
            Silent = crashes.Count(static c => c.Verdict == ComparisonVerdict.Silent),
            Traits = known.Sum(static c => c.Traits.Count),
            TraitsFound = known.Sum(static c => c.Found.Count),
        };
    }

    private static string Text(TraitLabel trait) => $"{trait.Kind} {trait.Field}";
}
