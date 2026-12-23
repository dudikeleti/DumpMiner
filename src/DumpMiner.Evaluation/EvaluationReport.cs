// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Evaluation;

/// <summary>
/// The accuracy of DumpMiner's rules on a labelled corpus, per rule, per problem, per OS and runtime, and per case, and
/// of its dump diff on the corpus's series. Published as a JSON Schema (<c>schemas/{version}/evaluation-report.schema.json</c>).
/// </summary>
public sealed record EvaluationReport
{
    /// <summary>Schema version this library writes.</summary>
    public const string CurrentSchemaVersion = "0.3";

    /// <summary>The JSON Schema of this report.</summary>
    public static PublishedSchema Schema { get; } = new("evaluation-report", CurrentSchemaVersion, "DumpMiner evaluation report", typeof(EvaluationReport));

    /// <summary>Version of the report format, "MAJOR.MINOR", versioned like the analysis report.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that ran the evaluation.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>What the corpus contained and how much of it could be analysed.</summary>
    public required CorpusSummary Corpus { get; init; }

    /// <summary>Accuracy of all rules together: an expected finding counts as found when any rule found it.</summary>
    public required Accuracy Overall { get; init; }

    /// <summary>Accuracy of each rule, ordered by rule ID.</summary>
    public required IReadOnlyList<RuleAccuracy> Rules { get; init; }

    /// <summary>Accuracy for each problem category, ordered by name.</summary>
    public required IReadOnlyList<ProblemAccuracy> Problems { get; init; }

    /// <summary>How the analysis named what was null or zero at the statements that crashed; null when no analysed case labels that.</summary>
    public required FaultingValueEvaluation? FaultingValues { get; init; }

    /// <summary>How the analysis compared the objects whose values were missing with the others of their type; null when no analysed case labels that.</summary>
    public required ComparisonEvaluation? Comparisons { get; init; }

    /// <summary>What the analysis found of the code that sets and uses the members whose values were missing; null when no analysed case labels that.</summary>
    public required UsageEvaluation? Usages { get; init; }

    /// <summary>Every case with each finding's verdict, ordered by case ID.</summary>
    public required IReadOnlyList<CaseResult> Cases { get; init; }

    /// <summary>How the diff did on the series cases: dumps of one process over time; null when the corpus has none or they were not evaluated.</summary>
    public required SeriesEvaluation? Series { get; init; }

    /// <summary>How long the analyses took. Not deterministic: ignore it when comparing reports.</summary>
    public required EvaluationTiming Timing { get; init; }
}

/// <summary>What a corpus contained.</summary>
public sealed record CorpusSummary
{
    /// <summary>Cases in the corpus.</summary>
    public required int Cases { get; init; }

    /// <summary>Cases that were analysed and scored.</summary>
    public required int Analyzed { get; init; }

    /// <summary>Cases that could not be analysed; their errors are in <see cref="EvaluationReport.Cases"/>.</summary>
    public required int Failed { get; init; }

    /// <summary>Operating systems the dumps were taken on.</summary>
    public required IReadOnlyList<string> OperatingSystems { get; init; }

    /// <summary>Target frameworks the scenarios ran on.</summary>
    public required IReadOnlyList<string> TargetFrameworks { get; init; }
}

/// <summary>The accuracy of one rule.</summary>
public sealed record RuleAccuracy
{
    /// <summary>Rule ID.</summary>
    public required string RuleId { get; init; }

    /// <summary>The rule's problem category.</summary>
    public required string Problem { get; init; }

    /// <summary>Analysed cases the rule applied to.</summary>
    public required int Cases { get; init; }

    /// <summary>Analysed cases where the rule's run was not scored: it did not apply or was not selected.</summary>
    public required int NotApplicable { get; init; }

    /// <summary>
    /// Analysed cases where the rule could not decide because the dump lacks data it reads, such as the heap, or because
    /// it does not read the dump's runtime, such as .NET Framework. They are not scored, and they are also counted in
    /// <see cref="NotApplicable"/>.
    /// </summary>
    public required int Inconclusive { get; init; }

    /// <summary>Accuracy on every case the rule applied to.</summary>
    public required Accuracy Accuracy { get; init; }

    /// <summary>Accuracy for each operating system and target framework, ordered by both.</summary>
    public required IReadOnlyList<SliceAccuracy> Slices { get; init; }
}

/// <summary>The accuracy of a rule on the cases of one operating system and target framework.</summary>
public sealed record SliceAccuracy
{
    /// <summary>Operating system.</summary>
    public required string Os { get; init; }

    /// <summary>Target framework.</summary>
    public required string TargetFramework { get; init; }

    /// <summary>Cases in the slice that the rule applied to.</summary>
    public required int Cases { get; init; }

    /// <summary>Accuracy on those cases.</summary>
    public required Accuracy Accuracy { get; init; }
}

/// <summary>How well one problem category is detected by all rules together.</summary>
public sealed record ProblemAccuracy
{
    /// <summary>Problem category.</summary>
    public required string Problem { get; init; }

    /// <summary>Rules that detect this problem; empty when no rule covers it.</summary>
    public required IReadOnlyList<string> Rules { get; init; }

    /// <summary>
    /// True positives are expected findings found by any rule, false negatives those no rule found; false positives
    /// and tolerated findings are counted per finding.
    /// </summary>
    public required Accuracy Accuracy { get; init; }
}

/// <summary>How long the analyses took.</summary>
public sealed record EvaluationTiming
{
    /// <summary>Median and maximum time to the first verdict over analysed cases; null when no case has one.</summary>
    public required Distribution? FirstVerdictMs { get; init; }

    /// <summary>Median and maximum time of a whole analysis over analysed cases; null when no case was analysed.</summary>
    public required Distribution? TotalMs { get; init; }

    /// <summary>The timing of each analysed case, ordered by case ID.</summary>
    public required IReadOnlyList<CaseTiming> Cases { get; init; }
}

/// <summary>The timing of one analysis, as its report gave it.</summary>
public sealed record CaseTiming
{
    /// <summary>Case ID.</summary>
    public required string Case { get; init; }

    /// <summary>Size of the dump file.</summary>
    public required long DumpBytes { get; init; }

    /// <summary>The analysis report's timing.</summary>
    public required AnalysisTiming Timing { get; init; }
}

/// <summary>The median and the maximum of a set of durations.</summary>
/// <param name="Median">Median.</param>
/// <param name="Max">Maximum.</param>
public sealed record Distribution(double Median, double Max)
{
    internal static Distribution? Of(IEnumerable<double> values)
    {
        double[] sorted = [.. values.Order()];
        if (sorted.Length == 0)
        {
            return null;
        }

        int middle = sorted.Length / 2;
        double median = sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        return new Distribution(Math.Round(median, 1), Math.Round(sorted[^1], 1));
    }
}
