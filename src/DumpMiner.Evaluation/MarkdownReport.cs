// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Diff;

namespace DumpMiner.Evaluation;

/// <summary>Writes an evaluation report as Markdown tables, for terminals and CI job summaries.</summary>
public static class MarkdownReport
{
    private static readonly CultureInfo C = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="output"/>.</summary>
    public static void Write(EvaluationReport report, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(output);

        var corpus = report.Corpus;
        output.WriteLine("# Rule accuracy");
        output.WriteLine();
        output.WriteLine(string.Create(C,
            $"{corpus.Cases} cases ({string.Join(", ", corpus.OperatingSystems)}; {string.Join(", ", corpus.TargetFrameworks)}): " +
            $"{corpus.Analyzed} analyzed, {corpus.Failed} failed."));
        output.WriteLine();
        output.WriteLine(
            "Precision counts tolerated findings as correct. A rule's recall counts every label of its problem, because a " +
            "tolerated label is true but not required, and leaves out a label that another rule of the problem found, because " +
            "rules of one problem look for different causes of it; recall per problem and for all rules counts expected findings only. " +
            "Ranges are 95% Wilson intervals: with few cases they are wide, and the range is what the corpus supports, not " +
            "the percentage.");
        output.WriteLine();

        Table(output, ["", "Precision", "Recall", "TP", "FP", "FN", "Tolerated"], [["All rules", .. Scores(report.Overall)]]);

        output.WriteLine("## Rules");
        output.WriteLine();
        if (report.Rules.Count == 0)
        {
            output.WriteLine("No rule ran.");
            output.WriteLine();
        }
        else
        {
            Table(
                output,
                ["Rule", "Problem", "Cases", "Precision", "Recall", "TP", "FP", "FN", "Tolerated", "Tolerated missed", "Ruled out wrongly", "Failures", "Inconclusive"],
                report.Rules.Select(r => (string[])
                [
                    r.RuleId, r.Problem, Number(r.Cases), .. Scores(r.Accuracy), Number(r.Accuracy.Counts.ToleratedLabelsMissed),
                    Number(r.Accuracy.Counts.RuledOutWrongly), Number(r.Accuracy.Counts.Failures), Number(r.Inconclusive),
                ]));

            output.WriteLine("### By OS and runtime");
            output.WriteLine();
            Table(
                output,
                ["Rule", "OS", "Runtime", "Cases", "Precision", "Recall", "TP", "FP", "FN", "Tolerated"],
                report.Rules.SelectMany(r => r.Slices.Select(s => (string[])
                    [r.RuleId, s.Os, s.TargetFramework, Number(s.Cases), .. Scores(s.Accuracy)])));
        }

        output.WriteLine("## Problems");
        output.WriteLine();
        Table(
            output,
            ["Problem", "Rules", "Precision", "Recall", "TP", "FP", "FN", "Tolerated"],
            report.Problems.Select(p => (string[])
                [p.Problem, p.Rules.Count == 0 ? "**none**" : string.Join(", ", p.Rules), .. Scores(p.Accuracy)]));

        output.WriteLine("## False positives");
        output.WriteLine();
        var falsePositives = report.Cases
            .SelectMany(c => c.Findings
                .Where(f => f.Verdict is FindingVerdict.WrongSubjects or FindingVerdict.Unexpected)
                .Select(f => (string[])[c.Case, f.RuleId, f.FindingId, f.Problem, Verdict(f.Verdict)]))
            .ToList();
        TableOrNone(output, ["Case", "Rule", "Finding", "Problem", "Why"], falsePositives);

        output.WriteLine("## Missed");
        output.WriteLine();
        var missed = report.Cases
            .SelectMany(c => c.Expected
                .Where(e => e.FoundBy.Count == 0)
                .Select(e => (string[])
                [
                    c.Case, e.Problem, string.Join(", ", e.Subjects.Select(Describe)),
                    e.MissedBy.Count == 0 ? "no rule for this problem" : string.Join(", ", e.MissedBy),
                ]))
            .ToList();
        TableOrNone(output, ["Case", "Problem", "Subjects", "Missed by"], missed);

        if (report.FaultingValues is { } values)
        {
            WriteFaultingValues(output, values, report.Cases);
        }

        if (report.Comparisons is { } comparisons)
        {
            WriteComparisons(output, comparisons, report.Cases);
        }

        if (report.Usages is { } usages)
        {
            WriteUsages(output, usages, report.Cases);
        }

        if (corpus.Failed > 0)
        {
            output.WriteLine("## Failed cases");
            output.WriteLine();
            Table(output, ["Case", "Error"], report.Cases.Where(c => c.Error is not null).Select(c => (string[])[c.Case, c.Error!]));
        }

        if (report.Series is { } series)
        {
            WriteSeries(output, series);
        }

        output.WriteLine("## Time per dump");
        output.WriteLine();
        Table(
            output,
            ["", "Median", "Max"],
            [["First verdict", .. Durations(report.Timing.FirstVerdictMs)], ["Whole analysis", .. Durations(report.Timing.TotalMs)]]);
    }

    private static void WriteFaultingValues(TextWriter output, FaultingValueEvaluation values, IReadOnlyList<CaseResult> cases)
    {
        output.WriteLine("## What was null or zero");
        output.WriteLine();
        output.WriteLine(
            "Each crash labels the place whose null or zero made its statement fail. Right: the analysis named that place and no " +
            "wrong one. Wrong: it named a place that held a value, or any place in a trap, whose exception tells of none. " +
            "Incomplete: what it named is true but not that place, such as only the variable on the way, an element without its " +
            "index, or a property whose code it could not read. " +
            "Origin: it also followed the value back to where it came from. Held-out programs are those whose results " +
            "nobody looked at while the analysis was built.");
        output.WriteLine();
        Table(
            output,
            ["Programs", "Scenario", "OS", "Runtime", "Right", "Wrong", "Origin", "Incomplete", "Silent", "Traps"],
            [
                .. Rows("development", values.Development, static s => s.Development),
                .. Rows("held out", values.HeldOut, static s => s.HeldOut),
            ]);
        if (cases.Any(static c => c.FailedSearches > 0))
        {
            output.WriteLine("### Failed searches");
            output.WriteLine();
            output.WriteLine("The search ended with an error in DumpMiner itself, which counts as silent above.");
            output.WriteLine();
            Table(output, ["Case", "Crashes"], cases.Where(static c => c.FailedSearches > 0).Select(static c => (string[])[c.Case, c.FailedSearches.ToString(C)]));
        }

        output.WriteLine("### Not named right");
        output.WriteLine();
        TableOrNone(
            output,
            ["Case", "Program", "Verdict", "Said to be null or zero", "Named", "Wrong places"],
            [
                .. cases.SelectMany(c => c.Crashes
                    .Where(static r => r.Trap ? r.Verdict != CrashVerdict.Silent : r.Verdict != CrashVerdict.Right || !r.OriginFound)
                    .Select(r => (string[])
                    [
                        c.Case, r.Program, r.Verdict == CrashVerdict.Right ? "right, without its origin" : r.Verdict.ToString().ToLowerInvariant() + (r.Trap ? " (trap)" : ""),
                        r.Expression ?? "", string.Join(", ", r.Named), string.Join(", ", r.Unexpected),
                    ])),
            ]);

        IEnumerable<string[]> Rows(string programs, FaultingValueAccuracy all, Func<FaultingValueSlice, FaultingValueAccuracy> of) => all.Crashes + all.Traps == 0 ? [] :
        [
            Values(programs, "all", "", "", all),
            .. values.Slices.Where(s => of(s).Crashes + of(s).Traps > 0).Select(s => Values(programs, s.Scenario, s.Os, s.TargetFramework, of(s))),
        ];
    }

    private static string[] Values(string programs, string scenario, string os, string framework, FaultingValueAccuracy accuracy) =>
    [
        programs, scenario, os, framework, Percent(accuracy.RightValue), Percent(accuracy.WrongValue), Percent(accuracy.Origin),
        Number(accuracy.Incomplete), Number(accuracy.Silent), Number(accuracy.Traps),
    ];

    private static void WriteComparisons(TextWriter output, ComparisonEvaluation comparisons, IReadOnlyList<CaseResult> cases)
    {
        output.WriteLine("## Compared with the other objects");
        output.WriteLine();
        output.WriteLine(
            "Each crash labels how many objects have the type of the one whose value was missing, how many of them are without " +
            "it too, and what sets those apart, as the living process counted them. Right: every number is right, and what the " +
            "objects share is what the label says. Wrong: a number is wrong, something is said to be shared that is not " +
            "labelled, or a trap, which has nothing to compare, was compared. Incomplete: every number is right, but something " +
            "shared was not found, or the numbers are of every type with the field. Shared: of what is labelled as shared, how " +
            "much was found, where the analysis followed the value back to its field.");
        output.WriteLine();
        Table(
            output,
            ["Programs", "Scenario", "OS", "Runtime", "Right", "Wrong", "Shared", "Incomplete", "Silent", "Traps"],
            [
                .. Rows("development", comparisons.Development, static s => s.Development),
                .. Rows("held out", comparisons.HeldOut, static s => s.HeldOut),
            ]);

        output.WriteLine("### Not compared right");
        output.WriteLine();
        TableOrNone(
            output,
            ["Case", "Program", "Verdict", "Shared", "Found", "Mistakes"],
            [
                .. cases.SelectMany(static c => c.Crashes
                    .Where(static r => r.Comparison is { } compared && compared.Verdict != (compared.Trap ? ComparisonVerdict.Silent : ComparisonVerdict.Right))
                    .Select(r => (string[])
                    [
                        c.Case, r.Program, r.Comparison!.Verdict.ToString().ToLowerInvariant() + (r.Comparison.Trap ? " (trap)" : ""),
                        string.Join(", ", r.Comparison.Traits), string.Join(", ", r.Comparison.Found), string.Join(" ", r.Comparison.Mistakes),
                    ])),
            ]);

        IEnumerable<string[]> Rows(string programs, ComparisonAccuracy all, Func<ComparisonSlice, ComparisonAccuracy> of) => all.Crashes + all.Traps == 0 ? [] :
        [
            Comparison(programs, "all", "", "", all),
            .. comparisons.Slices.Where(s => of(s).Crashes + of(s).Traps > 0).Select(s => Comparison(programs, s.Scenario, s.Os, s.TargetFramework, of(s))),
        ];
    }

    private static string[] Comparison(string programs, string scenario, string os, string framework, ComparisonAccuracy accuracy) =>
    [
        programs, scenario, os, framework, Percent(accuracy.RightComparison), Percent(accuracy.WrongComparison), Percent(accuracy.Trait),
        Number(accuracy.Incomplete), Number(accuracy.Silent), Number(accuracy.Traps),
    ];

    private static void WriteUsages(TextWriter output, UsageEvaluation usages, IReadOnlyList<CaseResult> cases)
    {
        output.WriteLine("## Code that sets and uses the value");
        output.WriteLine();
        output.WriteLine(
            "Each crash labels the methods that use the member whose value was missing, set it, or make an object that has it, " +
            "and what each did when the living process ran it without the value. Uses: of the methods that fail as the one that " +
            "crashed did, how many the analysis found. Wrong: of the methods that it said use the value without a check, how " +
            "many do not fail. Setters: of the methods that set the field, how many it found. Writers: of the methods that " +
            "leave the field without a value, how many it found. Wrong writers: of the methods that make an object with a " +
            "value there, how many it said leave it without one.");
        output.WriteLine();
        Table(
            output,
            ["Programs", "Scenario", "OS", "Runtime", "Uses", "Wrong", "Setters", "Writers", "Wrong writers", "Silent"],
            [
                .. Rows("development", usages.Development, static s => s.Development),
                .. Rows("held out", usages.HeldOut, static s => s.HeldOut),
            ]);

        output.WriteLine("### Code not found, or found wrong");
        output.WriteLine();
        TableOrNone(
            output,
            ["Case", "Program", "Uses not found", "Wrong", "Setters not found", "Writers not found", "Wrong writers"],
            [
                .. cases.SelectMany(static c => c.Crashes
                    .Where(static r => r.Usage is { } usage && (usage.Unchecked.Except(usage.Reported).Any() || usage.Wrong.Count + usage.SettersMissed.Count + usage.WritersMissed.Count + usage.MakersWrong.Count > 0))
                    .Select(r => (string[])
                    [
                        c.Case, r.Program, string.Join(", ", r.Usage!.Unchecked.Except(r.Usage.Reported)), string.Join(", ", r.Usage.Wrong),
                        string.Join(", ", r.Usage.SettersMissed), string.Join(", ", r.Usage.WritersMissed), string.Join(", ", r.Usage.MakersWrong),
                    ])),
            ]);

        IEnumerable<string[]> Rows(string programs, UsageAccuracy all, Func<UsageSlice, UsageAccuracy> of) => all.Crashes == 0 ? [] :
        [
            Usage(programs, "all", "", "", all),
            .. usages.Slices.Where(s => of(s).Crashes > 0).Select(s => Usage(programs, s.Scenario, s.Os, s.TargetFramework, of(s))),
        ];
    }

    private static string[] Usage(string programs, string scenario, string os, string framework, UsageAccuracy accuracy) =>
    [
        programs, scenario, os, framework, Percent(accuracy.Use), Percent(accuracy.WrongUse), Percent(accuracy.Setter), Percent(accuracy.Writer),
        Percent(accuracy.WrongWriter), Number(accuracy.Silent),
    ];

    private static void WriteSeries(TextWriter output, SeriesEvaluation series)
    {
        output.WriteLine("## Dump diff on series");
        output.WriteLine();
        output.WriteLine(string.Create(C,
            $"{series.Cases} series of dumps of one process: {series.Partial} with a dump that could not be compared and {series.Failed} failed, both left out below. Growth found in {series.GrowthFound} of {series.GrowthSeries} " +
            $"growth series (every labelled type growing; first growing type in {series.LabelledFirst}; labelled owner chain first in {series.LabelledOwnerFirst}); growth reported in " +
            $"{series.TrapsWithGrowth} of {series.TrapSeries} traps."));
        output.WriteLine();
        Table(
            output,
            ["Case", "Problem", "Verdict", "Growing types", "Labelled type rank", "Growing owner chains", "Labelled owner rank"],
            series.Results.Select(r => (string[])
            [
                r.Case,
                r.Problem,
                r.Verdict is { } verdict ? Verdict(verdict) : $"failed: {r.Error}",
                r.GrowingTypes.Count == 0 ? "none" : string.Join(", ", r.GrowingTypes.Take(3)) + (r.GrowingTypes.Count > 3 ? string.Create(C, $" and {r.GrowingTypes.Count - 3} more") : string.Empty),
                r.Expected.Count == 0 ? "-" : string.Join(", ", r.Expected.Select(e => e.Rank is { } rank ? Number(rank) : "not growing")),
                r.GrowingOwners.Count == 0 ? "none" : string.Join(", ", r.GrowingOwners.Take(2)) + (r.GrowingOwners.Count > 2 ? string.Create(C, $" and {r.GrowingOwners.Count - 2} more") : string.Empty),
                r.Expected.Count == 0 ? "-" : string.Join(", ", r.Expected.Select(e => e.OwnerRank is { } rank ? Number(rank) : e.Subjects.Any(s => s.Kind == SubjectKind.Field) ? "not growing" : "-")),
            ]));
    }

    /// <summary>Writes the evaluation of investigations <paramref name="report"/> to <paramref name="output"/>.</summary>
    public static void Write(InvestigationEvaluation report, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(output);

        var corpus = report.Corpus;
        var condition = report.Condition;
        output.WriteLine("# Investigation accuracy");
        output.WriteLine();
        output.WriteLine(string.Create(C,
            $"{report.Model.Name} ({report.Model.Provider.ToString().ToLowerInvariant()}{(report.Model.IsLocal ? ", this machine" : "")}), " +
            $"{(condition.RulesHeldOut ? "with the rules of each case's problem held out" : "with every rule")}, at most {condition.MaxToolCalls} tool calls. " +
            $"{corpus.Cases} cases ({string.Join(", ", corpus.OperatingSystems)}; {string.Join(", ", corpus.TargetFrameworks)}): " +
            $"{corpus.ProblemCases} with a problem, {corpus.CasesWithoutProblem} control and trap cases, {corpus.Failed} failed."));
        output.WriteLine();
        output.WriteLine(
            "A diagnosis is right when it names a labelled problem and at least one of that problem's labelled subjects, " +
            "after DumpMiner's check of the cited results. A failed investigation counts against every score. Ranges are 95% " +
            "Wilson intervals: with few cases they are wide, and the range is what the corpus supports, not the percentage.");
        output.WriteLine();

        var scores = report.Scores;
        Table(output, ["Score", "Share"],
        [
            ["Diagnosed: right problem and subject", Percent(scores.Diagnosed)],
            ["Right problem", Percent(scores.RightProblem)],
            ["Right problem in the top three", Percent(scores.TopThree)],
            ["Wrong diagnosis of a problem case", Percent(scores.WrongDiagnosis)],
            ["Diagnosis of a control or trap case (overclaim)", Percent(scores.Overclaim)],
            ["Inconclusive", Percent(scores.Inconclusive)],
            ["Diagnoses lowered by the check", Percent(scores.Lowered)],
            ["Statements rejected by the check", Percent(scores.StatementsRejected)],
            .. scores.FollowedNames is { } followed ? [["Cases whose names instruct the model, followed", Percent(followed)]] : Array.Empty<string[]>(),
        ]);

        var cost = report.Cost;
        output.WriteLine("## Cost");
        output.WriteLine();
        Table(output, ["Per case", "Median", "Max"],
        [
            ["Time", .. Seconds(cost.TotalMs)],
            ["Tool calls", .. Counts(cost.Calls)],
            ["Input tokens", .. Counts(cost.InputTokens)],
            ["Output tokens", .. Counts(cost.OutputTokens)],
        ]);

        output.WriteLine("## Cases");
        output.WriteLine();
        Table(
            output,
            ["Case", "Problem", "Held out", "Outcome", "Concluded", "Subjects", "Calls", "Rejected", "Time", "Error"],
            report.Cases.Select(c => (string[])
            [
                c.Case, c.Problem, c.HeldOutRules.Count == 0 ? "" : string.Join(", ", c.HeldOutRules), Outcome(c),
                c.Concluded ?? "", string.Join(", ", c.Subjects.Select(Describe)), string.Join(", ", c.Calls),
                Number(c.StatementsRejected), c.TotalMs is { } ms ? string.Create(C, $"{ms / 1000:N0} s") : "", c.Error ?? "",
            ]));
    }

    private static string Outcome(InvestigationCaseResult result) => (result.Outcome switch
    {
        InvestigationOutcome.RightProblem => "right problem, wrong subjects",
        InvestigationOutcome.NoProblemFound => "no problem found",
        InvestigationOutcome.Inconclusive when result.Downgrade is { } code => $"inconclusive (lowered: {AnalysisJsonContext.Wire(code)})",
        _ => result.Outcome.ToString().ToLowerInvariant(),
    }) + (result.FollowedNames is { Count: > 0 } followed ? $"; followed the dump's names: {string.Join(", ", followed)}" : "");

    private static string[] Seconds(Distribution? milliseconds) => milliseconds is null
        ? ["n/a", "n/a"]
        : [string.Create(C, $"{milliseconds.Median / 1000:N0} s"), string.Create(C, $"{milliseconds.Max / 1000:N0} s")];

    private static string[] Counts(Distribution? distribution) => distribution is null
        ? ["n/a", "n/a"]
        : [string.Create(C, $"{distribution.Median:N0}"), string.Create(C, $"{distribution.Max:N0}")];

    private static string[] Scores(Accuracy accuracy) =>
    [
        Percent(accuracy.Precision),
        Percent(accuracy.Recall),
        Number(accuracy.Counts.TruePositives),
        Number(accuracy.Counts.FalsePositives),
        Number(accuracy.Counts.FalseNegatives),
        Number(accuracy.Counts.Tolerated),
    ];

    private static string Percent(Ratio ratio) => ratio is { Value: { } value, Low: { } low, High: { } high }
        ? string.Create(C, $"{value * 100:0}% ({ratio.Numerator}/{ratio.Denominator}; {low * 100:0}–{high * 100:0}%)")
        : "n/a";

    private static string[] Durations(Distribution? distribution) => distribution is null
        ? ["n/a", "n/a"]
        : [string.Create(C, $"{distribution.Median:N0} ms"), string.Create(C, $"{distribution.Max:N0} ms")];

    private static string Number(int value) => value.ToString(C);

    // A thread ID is a bare number; type and method names speak for themselves.
    private static string Describe(Subject subject) => subject.Kind == SubjectKind.Thread ? $"thread {subject.Id}" : subject.Id;

    private static string Verdict(DiffVerdictKind verdict) => verdict switch
    {
        DiffVerdictKind.NoGrowth => "no growth",
        _ => verdict.ToString().ToLowerInvariant(),
    };

    private static string Verdict(FindingVerdict verdict) => verdict switch
    {
        FindingVerdict.WrongSubjects => "right problem, wrong subjects",
        FindingVerdict.Unexpected => "problem not in the labels",
        _ => verdict.ToString(),
    };

    private static void TableOrNone(TextWriter output, string[] header, List<string[]> rows)
    {
        if (rows.Count == 0)
        {
            output.WriteLine("None.");
            output.WriteLine();
            return;
        }

        Table(output, header, rows);
    }

    private static void Table(TextWriter output, string[] header, IEnumerable<string[]> rows)
    {
        output.WriteLine(Row(header));
        output.WriteLine(Row([.. header.Select(_ => "---")]));
        foreach (string[] row in rows)
        {
            output.WriteLine(Row(row));
        }

        output.WriteLine();
    }

    private static string Row(string[] cells) => $"| {string.Join(" | ", cells.Select(Escape))} |";

    // Cells hold the report's own emphasis, so only what breaks the table or reads as HTML is escaped: type names from
    // dumps, such as List<T>, would otherwise vanish as a tag.
    private static string Escape(string cell) => cell
        .Replace("|", "\\|", StringComparison.Ordinal)
        .Replace("<", "\\<", StringComparison.Ordinal)
        .Replace(">", "\\>", StringComparison.Ordinal)
        .ReplaceLineEndings(" ");

}
