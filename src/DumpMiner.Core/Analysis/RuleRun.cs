// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>What one rule concluded about a dump.</summary>
public sealed record RuleRun
{
    /// <summary>Stable rule ID, such as <c>DM0001</c>.</summary>
    public required string RuleId { get; init; }

    /// <summary>Short name of the rule.</summary>
    public required string Title { get; init; }

    /// <summary>The kind of problem the rule detects, in kebab case.</summary>
    public required string Problem { get; init; }

    /// <summary>How much of the dump the rule has to read.</summary>
    public required RuleCost Cost { get; init; }

    /// <summary>Documentation of the rule: what it detects, its evidence, and how to fix the problem.</summary>
    public required Uri HelpUri { get; init; }

    /// <summary>What the rule concluded.</summary>
    public required RuleOutcome Outcome { get; init; }

    /// <summary>
    /// Why the problem was ruled out, why the rule does not apply or could not decide, or why it failed, was skipped
    /// or was cancelled. When the rule found its problem: what findings of earlier rules already report of it, or
    /// null.
    /// </summary>
    public string? Message { get; init; }

    /// <summary>
    /// <see cref="Message"/> with each size it states to the byte, as SOS prints sizes, for a viewer that shows sizes so;
    /// null when it states no size.
    /// </summary>
    public string? ExactMessage { get; init; }

    /// <summary>
    /// A fact, as a sentence, that the rule saw while it ruled its problem out and that a reader must know before taking
    /// the dump for a healthy one, such as what holds most of the heap; null when there is none. <see cref="Message"/>
    /// holds it too, and the verdict states it when no rule reported a finding.
    /// </summary>
    public string? Notable { get; init; }

    /// <summary>
    /// Why the rule was skipped, could not decide, or was stopped, for programs. Null for a rule that found, ruled out
    /// or did not apply to its problem, and for a failed or cancelled rule unless the cause is known: a time limit, an
    /// engine crash, or running out of memory. A cancellation the caller asked for has none.
    /// </summary>
    public OutcomeReason? ReasonCode { get; init; }

    /// <summary>
    /// Findings that report the rule's problem: the ones it reported, then findings of rules that ran earlier that
    /// already report part of what it found, which it does not report again.
    /// </summary>
    public required IReadOnlyList<string> FindingIds { get; init; }

    /// <summary>Evidence for the outcome, such as what a rule examined before it ruled its problem out.</summary>
    public required IReadOnlyList<string> EvidenceIds { get; init; }

    /// <summary>What the rule examined, when it ruled its problem out.</summary>
    public required IReadOnlyList<Subject> Subjects { get; init; }
}

/// <summary>What a rule concluded.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<RuleOutcome>))]
public enum RuleOutcome
{
    /// <summary>The rule found its problem and reported findings.</summary>
    Found,

    /// <summary>The rule looked for its problem and showed that it is not present.</summary>
    RuledOut,

    /// <summary>
    /// The problem cannot occur in this dump, for example because a feature it needs is not in use. A rule that cannot
    /// look for its problem, because it does not read this runtime's data, is inconclusive instead.
    /// </summary>
    NotApplicable,

    /// <summary>
    /// The rule found nothing, but the dump does not hold all the data it reads, or the rule does not read this
    /// runtime's data, so its problem is neither confirmed nor ruled out. <see cref="RuleRun.ReasonCode"/> says which.
    /// </summary>
    Inconclusive,

    /// <summary>
    /// The rule threw an error, ran out of memory (<see cref="OutcomeReason.ResourceLimit"/>), or the engine process that
    /// ran it crashed (<see cref="OutcomeReason.EngineCrashed"/>); its problem is neither confirmed nor ruled out.
    /// </summary>
    Failed,

    /// <summary>The rule was not run: its cost is above the limit the caller set, or no runtime could be opened.</summary>
    Skipped,

    /// <summary>
    /// The analysis was cancelled, ran past its time limit (<see cref="OutcomeReason.TimeLimit"/>), or lost its engine
    /// process (<see cref="OutcomeReason.EngineCrashed"/>) before the rule finished.
    /// </summary>
    Cancelled,
}

/// <summary>How much of a dump a rule reads. Cheaper rules run first, so a first verdict comes early.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<RuleCost>))]
public enum RuleCost
{
    /// <summary>Reads runtime state and thread stacks; seconds even on large dumps.</summary>
    Stacks,

    /// <summary>Walks the managed heap; grows with the number of objects.</summary>
    Heap,
}

/// <summary>Why a rule was skipped, could not decide, or was stopped.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<OutcomeReason>))]
public enum OutcomeReason
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The rule's cost is above the limit the caller set.</summary>
    CostLimit,

    /// <summary>No .NET runtime in the dump could be opened.</summary>
    NoRuntime,

    /// <summary>
    /// The dump does not hold the whole managed heap, or was written during a garbage collection, so a heap walk can
    /// miss objects or references. A new dump that includes the heap can decide.
    /// </summary>
    HeapNotInDump,

    /// <summary>
    /// The heap walk sees every object and reference, but the dump lacks the contents of some objects, such as parts of
    /// large arrays that were never written, which macOS dumps leave out.
    /// </summary>
    HeapContentsPartial,

    /// <summary>
    /// The dump opened, but part of what it should hold is lost, as when the file was copied in part: no object can be read in a
    /// stretch of its heap, or it lacks threads that the runtime counts, or names of types or methods. An intact copy can decide.
    /// </summary>
    DumpDamaged,

    /// <summary>
    /// The dump does not describe the process's address space, only the memory it saved, such as a Windows minidump
    /// written without the memory information list. A dump with the memory map can decide.
    /// </summary>
    MemoryMapNotInDump,

    /// <summary>
    /// The dump leaves out the process's private memory, such as a Linux or macOS dump written without the heap. A
    /// dump that includes the heap can decide.
    /// </summary>
    MemoryNotInDump,

    /// <summary>
    /// The rule does not read this runtime's data, such as .NET Framework's thread pool, so it did not look for its
    /// problem. Another dump of the same runtime cannot decide either.
    /// </summary>
    RuntimeNotSupported,

    /// <summary>
    /// The analysis ran out of the time the caller or the server allowed, so the rule was stopped or never started. A
    /// larger limit can decide; a rule that the limit stops on a small dump may be stuck on a damaged one.
    /// </summary>
    TimeLimit,

    /// <summary>
    /// The engine process that analysed the dump ended unexpectedly, usually because the runtime's DAC crashed on a
    /// damaged dump. The rule that was running is failed; the rules after it never started.
    /// </summary>
    EngineCrashed,

    /// <summary>
    /// Neither the dump nor a file of the same build outside it holds the image of the module the request needs, as for
    /// a module generated at run time or a heap dump analysed away from the machine that wrote it.
    /// </summary>
    ImageNotFound,

    /// <summary>No thread of the dump has a managed exception, or the thread asked for has none.</summary>
    NoException,

    /// <summary>
    /// Code from the dump runs only inside a sandbox, and none could be made on this machine, as on Windows and macOS,
    /// or on Linux where unprivileged user namespaces are not allowed.
    /// </summary>
    SandboxUnavailable,

    /// <summary>
    /// DumpMiner ran out of memory, or of stack space, while the rule ran: a limit of the machine, not a bug and not a
    /// damaged dump. The rule failed; a machine with more memory can decide.
    /// </summary>
    ResourceLimit,

    /// <summary>
    /// The rule needs what DumpMiner reads in x64 dumps of Windows and Linux only, such as a thread's native frames, so it
    /// did not look for its problem. Another dump of the same program on the same platform cannot decide either.
    /// </summary>
    PlatformNotSupported,
}
