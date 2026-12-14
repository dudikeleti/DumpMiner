// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// An investigation of a dump by a language model that calls DumpMiner's tools, with every statement it made checked
/// against what the tools returned. Published as a JSON Schema (<c>schemas/{version}/investigation.schema.json</c>);
/// see <c>docs/investigate.md</c>.
/// </summary>
/// <remarks>
/// The rules decide; the model investigates. <see cref="RulesVerdict"/> is the analysis's own verdict, built by
/// templates, and <see cref="Conclusion"/> is the model's, which the evidence check can downgrade but never upgrade.
/// </remarks>
public sealed record Investigation
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the investigation.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>Whether the model reached a conclusion.</summary>
    public required InvestigationStatus Status { get; init; }

    /// <summary>The model that investigated, or would in a dry run.</summary>
    public required ModelInfo Model { get; init; }

    /// <summary>What the model was asked, and the limits it worked within.</summary>
    public required InvestigationRequest Request { get; init; }

    /// <summary>The dump's file name, without its directory.</summary>
    public required string Dump { get; init; }

    /// <summary>
    /// The verdict of the analysis the investigation started with, built by the rules' templates, never by a model;
    /// null when the analysis failed.
    /// </summary>
    public Verdict? RulesVerdict { get; init; }

    /// <summary>Every tool call, in order: first the fixed opening calls, then those the model asked for.</summary>
    public required IReadOnlyList<InvestigationStep> Steps { get; init; }

    /// <summary>The hypotheses the model held when it stopped: at most five, each supported, refuted or still open.</summary>
    public required IReadOnlyList<Hypothesis> Hypotheses { get; init; }

    /// <summary>
    /// What the model concluded, after the evidence check; null when it reached no usable conclusion, and when it was asked
    /// a question, which <see cref="Answer"/> answers.
    /// </summary>
    public Conclusion? Conclusion { get; init; }

    /// <summary>
    /// The model's answer to <see cref="InvestigationRequest.Question"/>, after the evidence check; null when it was not
    /// asked a question or gave no usable answer.
    /// </summary>
    public InvestigationAnswer? Answer { get; init; }

    /// <summary>Other problems the model weighed, with whether the evidence rules them out.</summary>
    public required IReadOnlyList<Alternative> Alternatives { get; init; }

    /// <summary>The model's other statements, each accepted or rejected by the evidence check.</summary>
    public required IReadOnlyList<Statement> Statements { get; init; }

    /// <summary>
    /// What to capture next time to decide what this dump cannot: recipes the model chose from DumpMiner's catalog,
    /// with commands DumpMiner wrote, never the model.
    /// </summary>
    public required IReadOnlyList<CaptureRecipe> NextCapture { get; init; }

    /// <summary>Exactly what was sent to the model, so a person can audit what left DumpMiner.</summary>
    public required InvestigationTranscript Sent { get; init; }

    /// <summary>Why the investigation stopped without a conclusion; null unless the status is failed.</summary>
    public ErrorDetail? Error { get; init; }

    /// <summary>Tokens the model reported over all its answers; null when it reported none or was not asked.</summary>
    public TokenUsage? Usage { get; init; }

    /// <summary>How long it took. Not deterministic: ignore it when comparing investigations.</summary>
    public required InvestigationTiming Timing { get; init; }
}

/// <summary>Whether an investigation reached a conclusion. New values may be added; treat an unknown one as failed.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<InvestigationStatus>))]
public enum InvestigationStatus
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The model concluded, and every statement was checked.</summary>
    Complete,

    /// <summary>
    /// There is no conclusion: the dump could not be opened, or the model could not be reached, failed, or gave no
    /// usable answer. The steps taken so far are kept.
    /// </summary>
    Failed,

    /// <summary>A dry run: the opening calls ran and the first request was prepared, but nothing was sent.</summary>
    NotSent,
}

/// <summary>What a model was asked to investigate, and within which limits.</summary>
public sealed record InvestigationRequest
{
    /// <summary>The user's question, which the model answers; null to find out what is wrong with the process.</summary>
    public string? Question { get; init; }

    /// <summary>
    /// What the question is about, such as an object or a thread: DumpMiner shows it to the model before the model starts;
    /// null when the question is about the whole dump.
    /// </summary>
    public InvestigationPlace? Place { get; init; }

    /// <summary>Most tool calls the model may ask for after the opening calls; 0 asks for a conclusion from the opening alone.</summary>
    public required int MaxToolCalls { get; init; }

    /// <summary>Whether tool results kept file paths, which can contain user and machine names.</summary>
    public required bool IncludePaths { get; init; }

    /// <summary>Whether tool results kept exception messages, which are text from the process's memory.</summary>
    public required bool IncludeExceptionMessages { get; init; }

    /// <summary>
    /// Whether tool results kept the text of strings and the elements of arrays of numbers, characters and Booleans,
    /// which can hold passwords, keys and personal data.
    /// </summary>
    public required bool IncludeObjectContents { get; init; }
}

/// <summary>What a question is about.</summary>
public sealed record InvestigationPlace
{
    /// <summary>What kind of place it is.</summary>
    public required PlaceKind Kind { get; init; }

    /// <summary>The place, as <see cref="Mention.Value"/> gives it.</summary>
    public required string Value { get; init; }
}

/// <summary>The model's answer to a question, after the evidence check.</summary>
public sealed record InvestigationAnswer
{
    /// <summary>
    /// The answer in the model's words, with the IDs it rests on, checked like every statement. A rejected summary is kept
    /// and shown as rejected: the check found something in it that the results do not show.
    /// </summary>
    public required Statement Summary { get; init; }

    /// <summary>
    /// True when the model says the results cannot decide the question; <see cref="Investigation.NextCapture"/> can say
    /// what would.
    /// </summary>
    public required bool CannotTell { get; init; }

    /// <summary>
    /// Questions the model suggests asking next to go on investigating, at most three, the most useful first; each
    /// mentions only names, threads, addresses and numbers that the results showed, and is about a place they showed.
    /// Null when the model suggested none, or none passed that check.
    /// </summary>
    public IReadOnlyList<NextQuestion>? NextQuestions { get; init; }
}

/// <summary>A question the model suggests asking next.</summary>
public sealed record NextQuestion
{
    /// <summary>The question, in the model's words.</summary>
    public required string Question { get; init; }

    /// <summary>What the question is about, as <see cref="InvestigationRequest.Place"/> takes it; null for the whole dump.</summary>
    public InvestigationPlace? About { get; init; }
}

/// <summary>One tool call of an investigation.</summary>
public sealed record InvestigationStep
{
    /// <summary>The ID the model cites the result by: <c>O1</c>, <c>O2</c>, and so on.</summary>
    public required string ObservationId { get; init; }

    /// <summary>Who chose the call: DumpMiner's fixed opening, or the model.</summary>
    public required StepOrigin Origin { get; init; }

    /// <summary>The tool, as the MCP server names it, such as <c>list_threads</c>.</summary>
    public required string Tool { get; init; }

    /// <summary>The arguments, as an object, without the dump's handle.</summary>
    public required JsonElement Arguments { get; init; }

    /// <summary>Why the model asked for the call, in its words; null for an opening call.</summary>
    public string? Reason { get; init; }

    /// <summary>The error code of a call that failed, such as <c>unknown-object</c>; null when it succeeded.</summary>
    public ErrorCode? Error { get; init; }

    /// <summary>Characters of the result shown to the model.</summary>
    public required int Characters { get; init; }

    /// <summary>Whether the result was cut to fit the model's context.</summary>
    public required bool Truncated { get; init; }

    /// <summary>How long the tool took, in milliseconds. Not deterministic.</summary>
    public required double DurationMs { get; init; }
}

/// <summary>Who chose a tool call.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<StepOrigin>))]
public enum StepOrigin
{
    /// <summary>One of the calls every investigation starts with.</summary>
    Opening,

    /// <summary>A call the model asked for.</summary>
    Model,
}

/// <summary>A possible explanation the model kept track of while it investigated.</summary>
public sealed record Hypothesis
{
    /// <summary><c>H1</c> to <c>H5</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The problem, in the vocabulary of the rule catalog's <c>problem</c>, or <c>other</c>.</summary>
    public required string Problem { get; init; }

    /// <summary>The hypothesis in the model's words.</summary>
    public required string Claim { get; init; }

    /// <summary>Where the model left it.</summary>
    public required HypothesisStatus Status { get; init; }

    /// <summary>Observation, finding, evidence or rule IDs the model gave for its status.</summary>
    public required IReadOnlyList<string> Citations { get; init; }
}

/// <summary>Where the model left a hypothesis.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<HypothesisStatus>))]
public enum HypothesisStatus
{
    /// <summary>Neither supported nor refuted yet.</summary>
    Open,

    /// <summary>The model says the evidence supports it.</summary>
    Supported,

    /// <summary>The model says the evidence refutes it.</summary>
    Refuted,
}

/// <summary>The model's conclusion, after the evidence check.</summary>
public sealed record Conclusion
{
    /// <summary>How firm the conclusion is, after the evidence check.</summary>
    public required ConclusionKind Kind { get; init; }

    /// <summary>
    /// The problem, in the vocabulary of the rule catalog's <c>problem</c>, or <c>other</c> for one no rule names;
    /// null when the model names none.
    /// </summary>
    public string? Problem { get; init; }

    /// <summary>
    /// The threads, types, methods, fields or modules the conclusion is about, named as findings name them. In a
    /// diagnosis, only those that the summary's citations show.
    /// </summary>
    public required IReadOnlyList<Subject> Subjects { get; init; }

    /// <summary>
    /// Subjects the model named in a diagnosis that the summary's citations do not show, left out of
    /// <see cref="Subjects"/>; null when there are none.
    /// </summary>
    public IReadOnlyList<Subject>? UncitedSubjects { get; init; }

    /// <summary>The conclusion in the model's words, with the IDs it rests on, checked like every statement.</summary>
    public required Statement Summary { get; init; }

    /// <summary>
    /// Why the evidence check lowered the model's own kind to <see cref="ConclusionKind.Inconclusive"/>; null when it
    /// kept it.
    /// </summary>
    public ConclusionDowngrade? Downgrade { get; init; }

    /// <summary>
    /// True when the conclusion names another problem than the cause the rules diagnosed with high confidence. The
    /// rules' verdict stands; read the conclusion as a disagreement to check.
    /// </summary>
    public required bool DisagreesWithRules { get; init; }
}

/// <summary>How firm a conclusion is.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ConclusionKind>))]
public enum ConclusionKind
{
    /// <summary>
    /// The model names a problem and its subjects, and the evidence check accepts the summary and at least one subject.
    /// </summary>
    Diagnosed,

    /// <summary>The model names a likely problem without enough evidence, or the evidence check did not accept its diagnosis.</summary>
    Inconclusive,

    /// <summary>The model found no problem. Like a clean verdict, this is not a clean bill of health.</summary>
    NoProblemFound,
}

/// <summary>Why the evidence check lowered a conclusion.</summary>
public sealed record ConclusionDowngrade
{
    /// <summary>What failed, for programs to act on.</summary>
    public required DowngradeCode Code { get; init; }

    /// <summary>What failed, as a sentence.</summary>
    public required string Message { get; init; }
}

/// <summary>Reasons to lower a diagnosis. New codes may be added; treat an unknown code as a downgrade.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<DowngradeCode>))]
public enum DowngradeCode
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The diagnosis names no problem.</summary>
    NoProblem,

    /// <summary>The diagnosis names no subject.</summary>
    NoSubject,

    /// <summary>The summary was rejected by the evidence check.</summary>
    SummaryRejected,

    /// <summary>No subject is in what the summary cites.</summary>
    UngroundedSubject,
}

/// <summary>Another problem the model weighed.</summary>
public sealed record Alternative
{
    /// <summary>The problem, in the vocabulary of the rule catalog's <c>problem</c>, or <c>other</c>.</summary>
    public required string Problem { get; init; }

    /// <summary>Whether the model says the evidence rules it out.</summary>
    public required AlternativeStatus Status { get; init; }

    /// <summary>Why, with the IDs it rests on, checked like every statement.</summary>
    public required Statement Reason { get; init; }
}

/// <summary>Whether the evidence rules an alternative out.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<AlternativeStatus>))]
public enum AlternativeStatus
{
    /// <summary>The model says the evidence rules it out.</summary>
    RuledOut,

    /// <summary>The model says it remains possible.</summary>
    Possible,
}

/// <summary>A way to capture what a dump lacks, from DumpMiner's catalog.</summary>
public sealed record CaptureRecipe
{
    /// <summary>The recipe's ID in the catalog, such as <c>full-dump</c>.</summary>
    public required string Id { get; init; }

    /// <summary>What it captures.</summary>
    public required string Title { get; init; }

    /// <summary>Why the model chose it, in its words.</summary>
    public required string Reason { get; init; }

    /// <summary>Commands to run, written by DumpMiner; <c>&lt;pid&gt;</c> stands for the process ID.</summary>
    public required IReadOnlyList<CaptureCommand> Commands { get; init; }
}

/// <summary>A command of a capture recipe.</summary>
public sealed record CaptureCommand
{
    /// <summary>Where it runs: <c>any</c>, <c>windows</c>, <c>linux</c> or <c>macos</c>.</summary>
    public required string Platform { get; init; }

    /// <summary>The command line.</summary>
    public required string Command { get; init; }
}

/// <summary>Everything sent to a model during an investigation.</summary>
public sealed record InvestigationTranscript
{
    /// <summary>The messages, in order, including the model's own earlier answers, which are sent back with each request.</summary>
    public required IReadOnlyList<TranscriptMessage> Messages { get; init; }

    /// <summary>Characters in the messages.</summary>
    public required int Characters { get; init; }

    /// <summary>Requests made to the model.</summary>
    public required int Requests { get; init; }

    /// <summary>
    /// What came along when the conversation had run out of room before this question and went on in a new window of
    /// the same size; null when it did not. <see cref="Messages"/> are then those of the new window.
    /// </summary>
    public CarriedConversation? Carried { get; init; }
}

/// <summary>
/// What of a conversation goes on in a new window: the earlier questions with the statements of their answers that
/// the evidence check accepted, and the results those statements cite, under the IDs they had. Other results are no
/// longer shown, and a statement that cites one is rejected.
/// </summary>
public sealed record CarriedConversation
{
    /// <summary>Earlier questions whose accepted statements came along, as text.</summary>
    public required int Questions { get; init; }

    /// <summary>Earlier questions left out, the oldest first, so that the newer ones fit.</summary>
    public required int QuestionsLeftOut { get; init; }

    /// <summary>The results shown again, by ID: the analysis, then those the accepted statements cite, newest question first, while they fit.</summary>
    public required IReadOnlyList<string> Results { get; init; }

    /// <summary>The results no longer shown, by ID.</summary>
    public required IReadOnlyList<string> Dropped { get; init; }
}

/// <summary>One message of an investigation's conversation with the model.</summary>
public sealed record TranscriptMessage
{
    /// <summary>Who the message is from, in the model's terms.</summary>
    public required TranscriptRole Role { get; init; }

    /// <summary>The message text.</summary>
    public required string Text { get; init; }
}

/// <summary>Roles of an investigation's messages.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<TranscriptRole>))]
public enum TranscriptRole
{
    /// <summary>DumpMiner's instructions.</summary>
    System,

    /// <summary>DumpMiner's requests and the tools' results.</summary>
    User,

    /// <summary>The model's answers.</summary>
    Assistant,
}

/// <summary>Durations of an investigation, in milliseconds.</summary>
public sealed record InvestigationTiming
{
    /// <summary>Time in tool calls.</summary>
    public required double ToolsMs { get; init; }

    /// <summary>Time waiting for the model.</summary>
    public required double ModelMs { get; init; }

    /// <summary>Time for the whole investigation.</summary>
    public required double TotalMs { get; init; }
}
