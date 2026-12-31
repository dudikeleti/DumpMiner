// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// What a rule concluded: it found its problem, ruled it out, the problem cannot occur in this dump, or the dump lacks
/// the data to decide.
/// </summary>
public union RuleResult(Detected, RuledOut, NotApplicable, Inconclusive);

/// <summary>The rule found its problem.</summary>
/// <param name="Findings">
/// The findings, created with <see cref="RuleContext.CreateFinding"/>; empty only when <see cref="ReportedBy"/> is not.
/// </param>
public sealed record Detected(IReadOnlyList<Finding> Findings)
{
    /// <summary>Cause-and-effect links from or to these findings, including findings of rules that ran earlier.</summary>
    public IReadOnlyList<CausalLink> Links { get; init; } = [];

    /// <summary>
    /// IDs of findings of rules that ran earlier and already report some of what this rule found, which it does not
    /// report again.
    /// </summary>
    public IReadOnlyList<string> ReportedBy { get; init; } = [];

    /// <summary>What the findings in <see cref="ReportedBy"/> report of this rule's problem, as a sentence.</summary>
    public string? Note { get; init; }

    /// <summary><see cref="Note"/> with each size it states to the byte, as SOS prints sizes; null when it states none.</summary>
    public string? ExactNote { get; init; }
}

/// <summary>The rule looked for its problem and showed that it is not present.</summary>
/// <param name="Reason">Why the problem is ruled out, as a sentence.</param>
public sealed record RuledOut(string Reason)
{
    /// <summary><see cref="Reason"/> with each size it states to the byte, as SOS prints sizes; null when it states none.</summary>
    public string? ExactReason { get; init; }

    /// <summary>
    /// A fact, as a sentence, that is no problem the rule can show but that a reader must know before taking the dump for
    /// a healthy one, such as what holds most of the heap. <see cref="Reason"/> holds it too, and the verdict repeats it
    /// when no rule reported a finding.
    /// </summary>
    public string? Notable { get; init; }

    /// <summary>
    /// Whether an object that a damaged dump lost can be what hides the problem, although the rule costs less than a walk of
    /// the heap, as where threads wait for a lock whose owner waits for a task.
    /// </summary>
    internal bool RestsOnObjects { get; init; }

    /// <summary>Evidence of what was examined.</summary>
    public IReadOnlyList<string> EvidenceIds { get; init; } = [];

    /// <summary>What was examined.</summary>
    public IReadOnlyList<Subject> Subjects { get; init; } = [];
}

/// <summary>
/// The problem cannot occur in this dump. A rule that cannot look for its problem, because it does not read this
/// runtime's data, returns <see cref="RuleContext.RuntimeNotSupported"/> instead: the problem may still be there.
/// </summary>
/// <param name="Reason">Why, as a sentence.</param>
public sealed record NotApplicable(string Reason);

/// <summary>
/// The dump lacks the data the rule needs to decide, or the rule does not read this runtime's data. A rule creates it
/// only for what the dump is known to lack, as <see cref="RuleContext.HeapShortfall"/> and the memory map's shortfall
/// report it, or for code that it could not read, so what it says is missing always matches the dump, or with
/// <see cref="RuleContext.RuntimeNotSupported"/>.
/// </summary>
public sealed record Inconclusive
{
    internal Inconclusive(OutcomeReason code, string reason)
    {
        Code = code;
        Reason = reason;
    }

    /// <summary>What is missing.</summary>
    public OutcomeReason Code { get; }

    /// <summary>Why the rule cannot decide, as a sentence.</summary>
    public string Reason { get; }

    /// <summary><see cref="Reason"/> with each size it states to the byte, as SOS prints sizes; null when it states none.</summary>
    public string? ExactReason { get; init; }

    /// <summary>Evidence of what was examined, and of what was not decided.</summary>
    public IReadOnlyList<string> EvidenceIds { get; init; } = [];
}
