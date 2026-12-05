// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// What a rule concluded: it found its problem, ruled it out, the problem cannot occur in this dump, or the dump lacks
/// the data to decide.
/// </summary>
public union RuleResult(Detected, RuledOut, NotApplicable, Inconclusive);

/// <summary>The rule found its problem.</summary>
/// <param name="Findings">The findings, created with <see cref="RuleContext.CreateFinding"/>; at least one.</param>
public sealed record Detected(IReadOnlyList<Finding> Findings)
{
    /// <summary>Cause-and-effect links from or to these findings, including findings of rules that ran earlier.</summary>
    public IReadOnlyList<CausalLink> Links { get; init; } = [];
}

/// <summary>The rule looked for its problem and showed that it is not present.</summary>
/// <param name="Reason">Why the problem is ruled out, as a sentence.</param>
public sealed record RuledOut(string Reason)
{
    /// <summary>Evidence of what was examined.</summary>
    public IReadOnlyList<string> EvidenceIds { get; init; } = [];

    /// <summary>What was examined.</summary>
    public IReadOnlyList<Subject> Subjects { get; init; } = [];
}

/// <summary>The problem cannot occur in this dump.</summary>
/// <param name="Reason">Why, as a sentence.</param>
public sealed record NotApplicable(string Reason);

/// <summary>
/// The dump lacks the data the rule needs to decide. Only <see cref="RuleContext.HeapShortfall"/> creates it, so what it
/// says is missing always matches the dump.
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
}
