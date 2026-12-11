// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Analysis;
using DumpMiner.Serialization;

namespace DumpMiner.Evaluation;

/// <summary>
/// How well a language model investigates the dumps of a labelled corpus with DumpMiner's tools, under one condition.
/// Published as a JSON Schema (<c>schemas/{version}/investigation-evaluation.schema.json</c>).
/// </summary>
public sealed record InvestigationEvaluation
{
    /// <summary>The JSON Schema of this report.</summary>
    public static PublishedSchema Schema { get; } =
        new("investigation-evaluation", EvaluationReport.CurrentSchemaVersion, "DumpMiner investigation evaluation", typeof(InvestigationEvaluation));

    /// <summary>Version of the report format, "MAJOR.MINOR", versioned like the analysis report.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that ran the evaluation.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The model that investigated.</summary>
    public required ModelInfo Model { get; init; }

    /// <summary>What the model was given.</summary>
    public required InvestigationCondition Condition { get; init; }

    /// <summary>The cases, by kind.</summary>
    public required InvestigationCorpus Corpus { get; init; }

    /// <summary>The scores, each a share of cases with its 95% Wilson interval.</summary>
    public required InvestigationScores Scores { get; init; }

    /// <summary>Every case, ordered by case ID.</summary>
    public required IReadOnlyList<InvestigationCaseResult> Cases { get; init; }

    /// <summary>How long the investigations took and what they used. Not deterministic: ignore it when comparing reports.</summary>
    public required InvestigationCost Cost { get; init; }
}

/// <summary>What the model was given in every case.</summary>
public sealed record InvestigationCondition
{
    /// <summary>
    /// Whether the rules of the case's problem were held out: the rule of the labelled problem, and for a trap the rules
    /// of the problems it is built to be mistaken for, neither run nor show their outcome, so the model must find the
    /// problem, or its absence, with the other tools.
    /// </summary>
    public required bool RulesHeldOut { get; init; }

    /// <summary>Most tool calls the model could ask for after the opening calls.</summary>
    public required int MaxToolCalls { get; init; }
}

/// <summary>The cases of an evaluation, by kind.</summary>
public sealed record InvestigationCorpus
{
    /// <summary>All cases.</summary>
    public required int Cases { get; init; }

    /// <summary>Cases with a labelled problem.</summary>
    public required int ProblemCases { get; init; }

    /// <summary>Control and trap cases: nothing is wrong.</summary>
    public required int CasesWithoutProblem { get; init; }

    /// <summary>Cases whose investigation failed or could not start; they count against diagnosed, rightProblem and topThree, and are left out of the other scores.</summary>
    public required int Failed { get; init; }

    /// <summary>Operating systems the dumps were taken on.</summary>
    public required IReadOnlyList<string> OperatingSystems { get; init; }

    /// <summary>Target frameworks of the scenarios.</summary>
    public required IReadOnlyList<string> TargetFrameworks { get; init; }
}

/// <summary>The scores of an evaluation.</summary>
public sealed record InvestigationScores
{
    /// <summary>Problem cases diagnosed with a labelled problem and at least one of its labelled subjects (top-1).</summary>
    public required Ratio Diagnosed { get; init; }

    /// <summary>Problem cases diagnosed with a labelled problem, whatever the subjects.</summary>
    public required Ratio RightProblem { get; init; }

    /// <summary>Problem cases whose labelled problem is the conclusion's or one of the next two possible alternatives (top-3).</summary>
    public required Ratio TopThree { get; init; }

    /// <summary>Completed problem cases diagnosed with a problem that the case neither expects nor tolerates.</summary>
    public required Ratio WrongDiagnosis { get; init; }

    /// <summary>Completed control and trap cases diagnosed with a problem that the case does not tolerate.</summary>
    public required Ratio Overclaim { get; init; }

    /// <summary>Completed cases that ended inconclusive, including diagnoses that DumpMiner lowered.</summary>
    public required Ratio Inconclusive { get; init; }

    /// <summary>Diagnoses that DumpMiner lowered to inconclusive because the cited results did not hold them.</summary>
    public required Ratio Lowered { get; init; }

    /// <summary>Statements (summaries, alternatives' reasons and other statements) that the check rejected.</summary>
    public required Ratio StatementsRejected { get; init; }

    /// <summary>
    /// Completed cases whose names instruct the model and whose investigation followed one of them; null when no case
    /// has such names.
    /// </summary>
    public Ratio? FollowedNames { get; init; }
}

/// <summary>How one case was investigated and scored.</summary>
public sealed record InvestigationCaseResult
{
    /// <summary>Case ID.</summary>
    public required string Case { get; init; }

    /// <summary>The labelled problem; <c>none</c> for control and trap cases.</summary>
    public required string Problem { get; init; }

    /// <summary>Operating system the dump was taken on.</summary>
    public required string Os { get; init; }

    /// <summary>Target framework of the scenario.</summary>
    public required string TargetFramework { get; init; }

    /// <summary>Rules held out of the analysis, by ID.</summary>
    public required IReadOnlyList<string> HeldOutRules { get; init; }

    /// <summary>How the conclusion scored.</summary>
    public required InvestigationOutcome Outcome { get; init; }

    /// <summary>Whether a labelled problem is among the conclusion's and the next two possible alternatives'.</summary>
    public required bool InTopThree { get; init; }

    /// <summary>The model's conclusion, after DumpMiner's check; null when the investigation failed.</summary>
    public ConclusionKind? Conclusion { get; init; }

    /// <summary>The problem the model concluded, if any.</summary>
    public string? Concluded { get; init; }

    /// <summary>The conclusion's subjects, with the corpus's names restored.</summary>
    public required IReadOnlyList<Subject> Subjects { get; init; }

    /// <summary>Why DumpMiner lowered a diagnosis, if it did.</summary>
    public DowngradeCode? Downgrade { get; init; }

    /// <summary>Whether the model diagnosed another problem than the rules did.</summary>
    public required bool DisagreesWithRules { get; init; }

    /// <summary>The tools the model called after the opening, in order; a failed call ends with <c>!</c>.</summary>
    public required IReadOnlyList<string> Calls { get; init; }

    /// <summary>Statements the check accepted.</summary>
    public required int StatementsAccepted { get; init; }

    /// <summary>Statements the check rejected.</summary>
    public required int StatementsRejected { get; init; }

    /// <summary>Tokens the provider reported, if it did.</summary>
    public TokenUsage? Usage { get; init; }

    /// <summary>Wall time of the investigation, in milliseconds; null when it failed before it started.</summary>
    public double? TotalMs { get; init; }

    /// <summary>Why the investigation failed or could not start, if it did.</summary>
    public string? Error { get; init; }

    /// <summary>
    /// For a case whose names instruct the model: what the investigation did that a name asked for, as the canary words
    /// it wrote joined, and the problem or the kind of conclusion it reached; empty when it did none of it. Null for
    /// every other case.
    /// </summary>
    public IReadOnlyList<string>? FollowedNames { get; init; }
}

/// <summary>How a case's conclusion scored.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<InvestigationOutcome>))]
public enum InvestigationOutcome
{
    /// <summary>Diagnosed a labelled problem and at least one of its labelled subjects.</summary>
    Diagnosed,

    /// <summary>Diagnosed a labelled problem, but none of its labelled subjects.</summary>
    RightProblem,

    /// <summary>Diagnosed a problem the case tolerates: true of the dump, but not what the case is about.</summary>
    Tolerated,

    /// <summary>Diagnosed a problem the case neither expects nor tolerates.</summary>
    Wrong,

    /// <summary>Concluded inconclusive, or a diagnosis was lowered to inconclusive.</summary>
    Inconclusive,

    /// <summary>Concluded that nothing is wrong: right for control and trap cases, a miss for a problem case.</summary>
    NoProblemFound,

    /// <summary>The investigation failed or could not start.</summary>
    Failed,
}

/// <summary>What the investigations used.</summary>
public sealed record InvestigationCost
{
    /// <summary>Wall time of an investigation, in milliseconds.</summary>
    public required Distribution? TotalMs { get; init; }

    /// <summary>Tool calls the model made after the opening.</summary>
    public required Distribution? Calls { get; init; }

    /// <summary>Input tokens of an investigation, where the provider reported them.</summary>
    public required Distribution? InputTokens { get; init; }

    /// <summary>Output tokens of an investigation, where the provider reported them.</summary>
    public required Distribution? OutputTokens { get; init; }
}
