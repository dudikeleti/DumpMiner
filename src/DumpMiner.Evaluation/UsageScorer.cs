// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using DumpMiner.Analysis;

namespace DumpMiner.Evaluation;

/// <summary>Checks what an analysis says of the code that sets and uses a member, against what each piece of it did when the living process ran it.</summary>
internal static partial class UsageScorer
{
    private const string NullReference = "System.NullReferenceException";

    public static UsageResult Score(CrashLabel crash, UsageLabel label, MemberUsage? said)
    {
        Dictionary<string, string?> uses = label.Uses.ToDictionary(static u => Name(u.Method), static u => u.Throws, StringComparer.Ordinal);
        string? crashed = crash.Method is { } method ? Name(method) : null;
        string[] reported = [.. Names(said?.Uses?.Items).Where(m => m != crashed)];
        string[] sets = Names(said?.Sets?.Items);
        string[] writers = [.. sets, .. Names(said?.Creations?.Items)];
        string[] setters = [.. label.Sets.Select(static s => Name(s.Method))];
        string[] leaving = [.. label.Sets.Concat(label.Makes).Where(static c => c.LeavesNothing).Select(static c => Name(c.Method)).Distinct(StringComparer.Ordinal)];
        string[] makers = [.. label.Makes.Where(static c => !c.LeavesNothing).Select(static c => Name(c.Method)).Except(leaving)];
        return new UsageResult
        {
            Silent = said is null,

            // One that throws something else for the missing value has a check of its own, or passes the value on to one.
            Unchecked = [.. uses.Where(u => u.Value == NullReference || (u.Value is not null && u.Value == crash.ExceptionType)).Select(static u => u.Key)],
            Reported = reported,
            Wrong = [.. reported.Where(m => uses.GetValueOrDefault(m) is null)],
            Setters = setters,
            SettersMissed = [.. setters.Except(sets)],
            Writers = leaving,
            WritersMissed = [.. leaving.Except(writers)],
            Makers = makers,
            MakersWrong = [.. makers.Intersect(Names(said?.Creations?.Items.Where(static c => !c.Sometimes)))],
        };
    }

    /// <summary>The code of all analysed cases together; null when they label none.</summary>
    public static UsageEvaluation? Summarize(IReadOnlyList<CaseResult> analyzed)
    {
        List<CaseResult> labelled = [.. analyzed.Where(static c => c.Crashes.Any(static r => r.Usage is not null))];
        return labelled.Count == 0 ? null : new UsageEvaluation
        {
            Development = Accuracy(labelled, heldOut: false),
            HeldOut = Accuracy(labelled, heldOut: true),
            Slices =
            [
                .. CrashScorer.Slices(labelled).Select(static g => new UsageSlice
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

    private static UsageAccuracy Accuracy(IEnumerable<CaseResult> cases, bool heldOut)
    {
        List<UsageResult> all = [.. cases.SelectMany(static c => c.Crashes).Where(c => c.HeldOut == heldOut).Select(static c => c.Usage).OfType<UsageResult>()];
        return new UsageAccuracy
        {
            Crashes = all.Count,
            Silent = all.Count(static u => u.Silent),
            Unchecked = all.Sum(static u => u.Unchecked.Count),
            UncheckedFound = all.Sum(static u => u.Unchecked.Intersect(u.Reported).Count()),
            Reported = all.Sum(static u => u.Reported.Count),
            Wrong = all.Sum(static u => u.Wrong.Count),
            Setters = all.Sum(static u => u.Setters.Count),
            SettersFound = all.Sum(static u => u.Setters.Count - u.SettersMissed.Count),
            Writers = all.Sum(static u => u.Writers.Count),
            WritersFound = all.Sum(static u => u.Writers.Count - u.WritersMissed.Count),
            Makers = all.Sum(static u => u.Makers.Count),
            MakersWrong = all.Sum(static u => u.MakersWrong.Count),
        };
    }

    private static string[] Names(IEnumerable<CodeLocation>? places) => [.. (places ?? []).Select(static p => Name(p.Method)).Distinct(StringComparer.Ordinal)];

    // The labels have a method of a generic type without the names of its type parameters.
    private static string Name(string method) => TypeArguments().Replace(method, string.Empty);

    [GeneratedRegex(@"`\d+|(?<=\w)<[A-Z]\w*(, [A-Z]\w*)*>(?=[.+]|$)")]
    private static partial Regex TypeArguments();
}
