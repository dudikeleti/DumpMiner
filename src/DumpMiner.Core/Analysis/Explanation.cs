// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// A language model's explanation of an analysis report, checked against the report's evidence.
/// Published as a JSON Schema (<c>schemas/{version}/explanation.schema.json</c>); see <c>docs/ai.md</c>.
/// </summary>
/// <remarks>
/// The model explains; it never decides. The verdict and findings in <see cref="Report"/> come from the rules, and
/// every statement the model makes is checked against the evidence it cites before it is accepted.
/// </remarks>
public sealed record Explanation
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the explanation.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>Whether the model answered.</summary>
    public required ExplanationStatus Status { get; init; }

    /// <summary>The model that was asked, or would be asked in a dry run.</summary>
    public required ModelInfo Model { get; init; }

    /// <summary>What the model was asked.</summary>
    public required ExplanationRequest Request { get; init; }

    /// <summary>Exactly what was sent to the model, so a person can audit what left DumpMiner.</summary>
    public required SentContent Sent { get; init; }

    /// <summary>The model's statements in the order it wrote them, each accepted or rejected by the evidence check.</summary>
    public required IReadOnlyList<Statement> Statements { get; init; }

    /// <summary>Why there is no answer; null unless the status is failed.</summary>
    public ErrorDetail? Error { get; init; }

    /// <summary>Tokens the model reported; null when it reported none or was not asked.</summary>
    public TokenUsage? Usage { get; init; }

    /// <summary>How long it took. Not deterministic: ignore it when comparing explanations.</summary>
    public required ExplanationTiming Timing { get; init; }

    /// <summary>The analysis report that was explained; the statements cite its finding, evidence and rule IDs.</summary>
    public required AnalysisReport Report { get; init; }
}

/// <summary>Whether a model answered. New values may be added; treat an unknown one as failed.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ExplanationStatus>))]
public enum ExplanationStatus
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The model answered and every statement was checked.</summary>
    Complete,

    /// <summary>There is no usable answer: the model could not be reached, failed, or its answer was cut off or malformed.</summary>
    Failed,

    /// <summary>A dry run: the content was prepared but not sent.</summary>
    NotSent,
}

/// <summary>A language model and where it runs.</summary>
public sealed record ModelInfo
{
    /// <summary>The API used to reach the model.</summary>
    public required ModelProvider Provider { get; init; }

    /// <summary>The model's name, as the provider knows it.</summary>
    public required string Name { get; init; }

    /// <summary>The endpoint, without credentials or query.</summary>
    public required string Endpoint { get; init; }

    /// <summary>True when the endpoint is on this machine, so nothing left it.</summary>
    public required bool IsLocal { get; init; }
}

/// <summary>APIs DumpMiner can talk to a model through. New providers may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ModelProvider>))]
public enum ModelProvider
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Ollama's own API, usually a model on this machine.</summary>
    Ollama,

    /// <summary>The OpenAI chat API, or any service compatible with it, such as OpenRouter or a local server.</summary>
    [JsonStringEnumMemberName("openai")]
    OpenAI,
}

/// <summary>What a model was asked about a report.</summary>
public sealed record ExplanationRequest
{
    /// <summary>The user's question; null to explain the verdict and the findings.</summary>
    public string? Question { get; init; }

    /// <summary>Findings the explanation focuses on; empty for all of them.</summary>
    public required IReadOnlyList<string> FindingIds { get; init; }

    /// <summary>
    /// Whether exception messages were sent. They are text from the process's memory and can contain personal data
    /// or secrets, so they are withheld unless the user asks for them.
    /// </summary>
    public required bool IncludeExceptionMessages { get; init; }

    /// <summary>
    /// Whether file paths in the report's text were sent as they are. They can contain user and machine names, so
    /// anything that looks like an absolute path is replaced with &lt;path&gt; unless the user asks for them.
    /// </summary>
    public required bool IncludePaths { get; init; }
}

/// <summary>The content sent to a model.</summary>
public sealed record SentContent
{
    /// <summary>The messages, in order.</summary>
    public required IReadOnlyList<SentMessage> Messages { get; init; }

    /// <summary>Total characters in the messages.</summary>
    public required int Characters { get; init; }

    /// <summary>Exception messages, including those of failed rules, found in the report but not sent.</summary>
    public required int WithheldExceptionMessages { get; init; }

    /// <summary>Stack frames left out because only the innermost frames of each stack are sent.</summary>
    public required int OmittedFrames { get; init; }

    /// <summary>Findings left out because the report is too long for a model; the most important ones are sent.</summary>
    public int OmittedFindings { get; init; }

    /// <summary>
    /// Pieces of evidence left out because the report is too long for a model: those of the findings left out, and all but
    /// the first few of the same kind that a finding sent rests on.
    /// </summary>
    public int OmittedEvidence { get; init; }
}

/// <summary>One message sent to a model.</summary>
public sealed record SentMessage
{
    /// <summary>Who the message is from, in the model's terms.</summary>
    public required MessageRole Role { get; init; }

    /// <summary>The message text.</summary>
    public required string Text { get; init; }
}

/// <summary>Roles of chat messages.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MessageRole>))]
public enum MessageRole
{
    /// <summary>Instructions to the model.</summary>
    System,

    /// <summary>The request and the report content.</summary>
    User,
}

/// <summary>One statement of a model, and whether the evidence supports it.</summary>
public sealed record Statement
{
    /// <summary>What kind of statement the model says it is.</summary>
    public required StatementKind Kind { get; init; }

    /// <summary>The statement as the model wrote it.</summary>
    public required string Text { get; init; }

    /// <summary>IDs of the findings, evidence or rules the model cites for it.</summary>
    public required IReadOnlyList<string> Citations { get; init; }

    /// <summary>Whether the statement passed the evidence check.</summary>
    public required StatementStatus Status { get; init; }

    /// <summary>Why the statement was rejected; null when it was accepted.</summary>
    public StatementRejection? Rejection { get; init; }

    /// <summary>
    /// What an accepted statement names that the check found in what it cites, each as the place it is there, so that a
    /// program can link it; null for a rejected statement, and when the statement names no such place.
    /// </summary>
    public IReadOnlyList<Mention>? Mentions { get; init; }
}

/// <summary>A place an accepted statement names: an object, a thread, a type, a method, a module, a finding or evidence.</summary>
public sealed record Mention
{
    /// <summary>The words of the statement that name it, as written.</summary>
    public required string Text { get; init; }

    /// <summary>
    /// Where <see cref="Text"/> starts in the statement's text, counted in UTF-16 code units, as .NET and JavaScript index
    /// strings.
    /// </summary>
    public required int Start { get; init; }

    /// <summary>What it is, as the result that shows it says.</summary>
    public required PlaceKind Kind { get; init; }

    /// <summary>
    /// The value a command takes for it: an object's address, a thread's managed thread ID, a type's full name, a
    /// method's address (its method descriptor or an address in its code), a module's file name, a finding or evidence ID.
    /// </summary>
    public required string Value { get; init; }
}

/// <summary>Kinds of place in a dump. New kinds may be added; treat an unknown one as text without a link.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<PlaceKind>))]
public enum PlaceKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>An object on the heap, by its address.</summary>
    [JsonStringEnumMemberName("object")]
    HeapObject,

    /// <summary>A managed thread, by its managed thread ID.</summary>
    Thread,

    /// <summary>A type, by its full name.</summary>
    Type,

    /// <summary>A lock, by the address of the object it locks.</summary>
    Lock,

    /// <summary>A method, by its method descriptor or an address in its native code.</summary>
    Method,

    /// <summary>A module, by its file name.</summary>
    Module,

    /// <summary>A finding of the analysis, by its ID.</summary>
    Finding,

    /// <summary>An evidence item of the analysis, by its ID.</summary>
    Evidence,
}

/// <summary>Kinds of statement. New kinds may be added; treat an unknown one as an inference.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<StatementKind>))]
public enum StatementKind
{
    /// <summary>Something the cited items show.</summary>
    Fact,

    /// <summary>A conclusion the model draws from the cited items.</summary>
    Inference,

    /// <summary>What to check or change next. General advice, so the code names in it are not checked.</summary>
    Suggestion,
}

/// <summary>Whether a statement passed the evidence check.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<StatementStatus>))]
public enum StatementStatus
{
    /// <summary>
    /// Every citation exists; every address, thread and link in it, and in facts and inferences every code name, appears
    /// in what it cites; and every count, size and percentage in facts and inferences is in what the model was given.
    /// </summary>
    Accepted,

    /// <summary>The check failed; show the statement as rejected, never as a fact.</summary>
    Rejected,
}

/// <summary>Why a statement was rejected.</summary>
public sealed record StatementRejection
{
    /// <summary>What failed, for programs to act on.</summary>
    public required RejectionCode Code { get; init; }

    /// <summary>What failed, as a sentence.</summary>
    public required string Message { get; init; }
}

/// <summary>Reasons to reject a statement. New codes may be added; treat an unknown code as a rejection.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<RejectionCode>))]
public enum RejectionCode
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The statement cites nothing.</summary>
    NoCitation,

    /// <summary>The statement cites or names an ID that was not sent to the model.</summary>
    UnknownCitation,

    /// <summary>The statement names an address that is not in the items it cites.</summary>
    UngroundedAddress,

    /// <summary>The statement names a thread that is not in the items it cites.</summary>
    UngroundedThread,

    /// <summary>The statement names a type, method or module that is not in the items it cites.</summary>
    UngroundedName,

    /// <summary>The statement contains a web or file link that is not in the items it cites.</summary>
    UngroundedLink,

    /// <summary>
    /// The statement states a count, size or percentage that is in nothing the model was given, such as a sum, and is not
    /// the share of a total in the items it cites.
    /// </summary>
    UngroundedNumber,
}

/// <summary>Tokens a model reported for one request.</summary>
public sealed record TokenUsage
{
    /// <summary>Tokens read; null when not reported.</summary>
    public long? InputTokens { get; init; }

    /// <summary>Tokens written; null when not reported.</summary>
    public long? OutputTokens { get; init; }
}

/// <summary>Durations of an explanation, in milliseconds.</summary>
public sealed record ExplanationTiming
{
    /// <summary>Time waiting for the model; null when it was not asked.</summary>
    public double? ModelMs { get; init; }

    /// <summary>Time for the whole command.</summary>
    public required double TotalMs { get; init; }
}
