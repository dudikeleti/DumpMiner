// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>Something a rule found in the dump.</summary>
public sealed record Finding
{
    /// <summary>Identifier within the report: <c>F1</c>, <c>F2</c>, ...</summary>
    public required string Id { get; init; }

    /// <summary>Stable ID of the rule that found it, such as <c>DM0001</c>.</summary>
    public required string RuleId { get; init; }

    /// <summary>
    /// The kind of problem, in kebab case, such as <c>deadlock</c>. Each rule detects one kind. New kinds are
    /// added without a schema change, so treat an unknown value as an opaque name.
    /// </summary>
    public required string Problem { get; init; }

    /// <summary>The part this finding plays in the story of the failure.</summary>
    public required FindingRole Role { get; init; }

    /// <summary>How much harm the problem does, independent of how sure the rule is.</summary>
    public required Severity Severity { get; init; }

    /// <summary>How strongly the evidence supports the finding.</summary>
    public required Confidence Confidence { get; init; }

    /// <summary>
    /// What keeps the confidence below high, in a sentence or two: what one dump cannot show, such as whether the
    /// program keeps objects alive on purpose, or which of the dump's parts the rule could not read. Null when the
    /// confidence is high, and from rules that do not say.
    /// </summary>
    public string? Doubt { get; init; }

    /// <summary>The finding as a sentence, rendered from the rule's template.</summary>
    public required FindingMessage Message { get; init; }

    /// <summary>The threads, types, methods and objects the finding is about, in machine-readable form.</summary>
    public required IReadOnlyList<Subject> Subjects { get; init; }

    /// <summary>Evidence that supports the finding.</summary>
    public required IReadOnlyList<string> EvidenceIds { get; init; }

    /// <summary>
    /// Problems the finding could also be that the rule did not check, and why. A UI thread blocked on a task, for
    /// example, is also a deadlock when the task needs a callback queued to that thread, which only the heap shows. An
    /// empty list means the rule names no such problem; it does not rule any other problem out.
    /// </summary>
    public required IReadOnlyList<NotCheckedProblem> NotChecked { get; init; }
}

/// <summary>A problem a finding could also be, which its rule did not check.</summary>
public sealed record NotCheckedProblem
{
    /// <summary>The problem, named as a finding's own problem is, such as <c>deadlock</c>.</summary>
    public required string Problem
    {
        get;
        init => field = RuleDescriptor.KebabCase().IsMatch(value) ? value : throw new ArgumentException($"'{value}' is not a kebab-case problem name.", nameof(value));
    }

    /// <summary>Why the rule did not check it.</summary>
    public required NotCheckedReason ReasonCode { get; init; }
}

/// <summary>Why a rule did not check a problem a finding could also be.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<NotCheckedReason>))]
public enum NotCheckedReason
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// The dump does not hold the whole managed heap, or was written during a garbage collection. Same as a rule's
    /// <c>heap-not-in-dump</c>: a new dump that includes the heap can decide.
    /// </summary>
    HeapNotInDump,

    /// <summary>
    /// The thread's <c>Thread</c> object, which holds its synchronization context, was not found, or its fields are not
    /// the ones DumpMiner reads or cannot be read.
    /// </summary>
    SynchronizationContextNotFound,

    /// <summary>
    /// The thread has no synchronization context, so there is no queue to read. A continuation queued through a context
    /// the thread had before, such as one an <c>await</c> captured before the code removed it, is not seen.
    /// </summary>
    NoSynchronizationContext,

    /// <summary>
    /// The thread's stack does not show the task it waits for together with the waiter that <c>Task.Wait</c> or
    /// <c>Task.WaitAll</c> registers on it, as while <c>Task.Wait</c> still spins before it registers the waiter. A dump
    /// taken a moment later can decide.
    /// </summary>
    WaiterNotOnStack,

    /// <summary>DumpMiner does not read the queue of the thread's kind of synchronization context.</summary>
    UnsupportedSynchronizationContext,

    /// <summary>What the check must read is larger than DumpMiner reads.</summary>
    SearchLimit,
}

/// <summary>The part a finding plays in the story of a failure.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<FindingRole>))]
public enum FindingRole
{
    /// <summary>The root cause.</summary>
    Cause,

    /// <summary>How the cause turned into the failure, such as thread-pool starvation behind a deadlock.</summary>
    Mechanism,

    /// <summary>What was observed, such as requests that time out.</summary>
    Symptom,

    /// <summary>Made the failure worse or more likely, but did not cause it.</summary>
    Contributing,

    /// <summary>A real problem that is unrelated to the main failure.</summary>
    Separate,

    /// <summary>A fact worth knowing that is not a problem.</summary>
    Info,
}

/// <summary>How much harm a problem does.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<Severity>))]
public enum Severity
{
    /// <summary>Not a problem.</summary>
    Info,

    /// <summary>Minor or local impact.</summary>
    Low,

    /// <summary>Degrades the process, such as slow requests or growing memory.</summary>
    Medium,

    /// <summary>Breaks a significant part of the process, such as a stuck request pipeline.</summary>
    High,

    /// <summary>The process crashed, hangs, or will run out of a resource.</summary>
    Critical,
}

/// <summary>How strongly the evidence supports a finding.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<Confidence>))]
public enum Confidence
{
    /// <summary>A heuristic match; other explanations are as likely.</summary>
    Low,

    /// <summary>Strong indicators, but at least one alternative explanation is not excluded.</summary>
    Medium,

    /// <summary>The evidence proves the finding, such as a cycle in the lock wait-for graph.</summary>
    High,
}

/// <summary>A finding's sentence, with the nouns in it linked to evidence.</summary>
public sealed record FindingMessage
{
    /// <summary>The rendered sentence.</summary>
    public required string Text { get; init; }

    /// <summary>
    /// The template the text was rendered from, one of the rule's message templates: <c>{0}</c>, <c>{1}</c>, ... stand
    /// for the arguments in order, and <c>{{</c> and <c>}}</c> for literal braces. A viewer finds where each argument
    /// sits in the text from it.
    /// </summary>
    public required string Template { get; init; }

    /// <summary>The values inserted into the template, in argument order.</summary>
    public required IReadOnlyList<MessageArgument> Arguments { get; init; }
}

/// <summary>A value inserted into a message template.</summary>
public sealed record MessageArgument
{
    /// <summary>The inserted text.</summary>
    public required string Text { get; init; }

    /// <summary>Evidence that shows this value, so a viewer can open it from the sentence; null when there is none.</summary>
    public string? EvidenceId { get; init; }

    /// <summary>
    /// The inserted text with each size it states to the byte, as SOS prints sizes, for a viewer that shows sizes so;
    /// null when it states no size.
    /// </summary>
    public string? ExactText { get; init; }
}

/// <summary>A machine-readable reference to something a finding is about.</summary>
public sealed partial record Subject
{
    /// <summary>What kind of thing the subject is.</summary>
    public required SubjectKind Kind { get; init; }

    /// <summary>
    /// The subject's identity: managed thread ID for a thread, full type name for a type,
    /// <c>Namespace.Type.Method</c> for a method, address for an object, <c>Namespace.Type.Field</c> for a field,
    /// file name for a module, W3C trace ID (32 lowercase hex digits) for a trace. An async method or iterator is named
    /// as written, such as <c>Shop.Notifier.OnShipped</c>, not by the <c>Shop.Notifier+&lt;OnShipped&gt;d__0.MoveNext</c>
    /// that stacks show.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>Creates a thread subject.</summary>
    public static Subject Thread(int managedThreadId) =>
        new() { Kind = SubjectKind.Thread, Id = managedThreadId.ToString(CultureInfo.InvariantCulture) };

    /// <summary>Creates a type subject.</summary>
    public static Subject Type(string fullName) => Create(SubjectKind.Type, fullName);

    /// <summary>
    /// Creates a method subject from <c>Namespace.Type.Method</c>. The <c>MoveNext</c> of a compiler-generated
    /// async or iterator state machine becomes the method it was generated from, a lambda or a local function included.
    /// </summary>
    public static Subject Method(string fullName) => Create(SubjectKind.Method, fullName) with { Id = SourceMethod(fullName) };

    // The compiler writes the dots of an explicit interface implementation's name as hyphens, which no C# name holds.
    private static string SourceMethod(string fullName) =>
        StateMachineMoveNext().Match(fullName) is { Success: true } match
            ? $"{match.Groups["type"].Value}.{match.Groups["method"].Value.Replace('-', '.')}"
            : fullName;

    /// <summary>Creates a heap object subject.</summary>
    public static Subject HeapObject(ulong address) => new() { Kind = SubjectKind.HeapObject, Id = Hex.Address(address) };

    /// <summary>Creates a field subject from <c>Namespace.Type.Field</c>.</summary>
    public static Subject Field(string fullName) => Create(SubjectKind.Field, fullName);

    /// <summary>Creates a module subject.</summary>
    public static Subject Module(string fileName) => Create(SubjectKind.Module, fileName);

    /// <summary>Creates a trace subject from a W3C trace ID: 32 lowercase hex digits, not all zero.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="traceId"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="traceId"/> is not a W3C trace ID.</exception>
    public static Subject Trace(string traceId)
    {
        ArgumentNullException.ThrowIfNull(traceId);
        return ThreadTraces.IsW3CId(traceId, 32) ? Create(SubjectKind.Trace, traceId) : throw new ArgumentException($"'{traceId}' is not a W3C trace ID.", nameof(traceId));
    }

    private static Subject Create(SubjectKind kind, string id, [CallerArgumentExpression(nameof(id))] string? name = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(id, name);
        return new() { Kind = kind, Id = id };
    }

    // The state machine of a method is named <Method>d__4, that of a lambda or a local function <<Method>b__0>d.
    [GeneratedRegex(@"^(?<type>.+?)\+<(?<method>[^+]+)>d(__\d+)?(<.+>)?\.MoveNext$", RegexOptions.ExplicitCapture)]
    private static partial Regex StateMachineMoveNext();
}

/// <summary>Kinds of subject. New kinds may be added; treat an unknown kind as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<SubjectKind>))]
public enum SubjectKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A managed thread.</summary>
    Thread,

    /// <summary>A type.</summary>
    Type,

    /// <summary>A method.</summary>
    Method,

    /// <summary>A heap object.</summary>
    [JsonStringEnumMemberName("object")]
    HeapObject,

    /// <summary>A field, usually a static field that keeps objects alive.</summary>
    Field,

    /// <summary>A loaded module.</summary>
    Module,

    /// <summary>
    /// A distributed trace that the work belongs to, which a tracing system such as OpenTelemetry can look up by its ID.
    /// </summary>
    Trace,
}

/// <summary>A cause-and-effect link between two findings.</summary>
public sealed record CausalLink
{
    /// <summary>ID of the finding the link starts at.</summary>
    public required string From { get; init; }

    /// <summary>ID of the finding the link points to.</summary>
    public required string To { get; init; }

    /// <summary>How the first finding affects the second.</summary>
    public required CausalRelation Relation { get; init; }
}

/// <summary>How one finding affects another.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<CausalRelation>))]
public enum CausalRelation
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The first finding causes the second.</summary>
    Causes,

    /// <summary>The first finding makes the second worse or more likely.</summary>
    ContributesTo,
}
