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
    /// Why the problem was ruled out, why the rule does not apply, or why it failed, was skipped or was cancelled;
    /// null when the rule found its problem.
    /// </summary>
    public string? Message { get; init; }

    /// <summary>Findings the rule reported.</summary>
    public required IReadOnlyList<string> FindingIds { get; init; }

    /// <summary>Evidence for the outcome, such as what a rule examined before it ruled its problem out.</summary>
    public required IReadOnlyList<string> EvidenceIds { get; init; }

    /// <summary>What the rule examined, when it ruled its problem out.</summary>
    public required IReadOnlyList<Subject> Subjects { get; init; }

    /// <summary>Time the rule took.</summary>
    public required double DurationMs { get; init; }
}

/// <summary>What a rule concluded.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<RuleOutcome>))]
public enum RuleOutcome
{
    /// <summary>The rule found its problem and reported findings.</summary>
    Found,

    /// <summary>The rule looked for its problem and showed that it is not present.</summary>
    RuledOut,

    /// <summary>The rule cannot run on this dump, for example because the dump has no heap.</summary>
    NotApplicable,

    /// <summary>The rule threw an error; its problem is neither confirmed nor ruled out.</summary>
    Failed,

    /// <summary>The rule was not selected, for example because of a cost limit.</summary>
    Skipped,

    /// <summary>The analysis was cancelled before the rule finished.</summary>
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
