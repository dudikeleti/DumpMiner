// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>What to analyse and how.</summary>
public sealed record AnalysisOptions
{
    /// <summary>How to open the dump.</summary>
    public DumpOpenOptions Dump { get; init; } = new();

    /// <summary>IDs of the rules to run; <see langword="null"/> runs every rule.</summary>
    public IReadOnlySet<string>? RuleIds { get; init; }

    /// <summary>The most expensive rules to run; more expensive rules are reported as skipped.</summary>
    public RuleCost MaxCost { get; init; } = RuleCost.Heap;

    /// <summary>
    /// The most time the analysis may take, opening the dump included when the runner opens it; null for no limit.
    /// The runner stops the rule that is running when it passes, if the rule observes cancellation, and reports it and
    /// the rules after it as cancelled with <see cref="OutcomeReason.TimeLimit"/>.
    /// </summary>
    public TimeSpan? TimeLimit { get; init; }

    /// <summary>
    /// The time limit as it was set, which the verdict names when checks ran past it; null names <see cref="TimeLimit"/>.
    /// A caller that spent part of a longer limit before the analysis started, opening the dump for one, passes the rest
    /// in <see cref="TimeLimit"/> and the whole limit here.
    /// </summary>
    public TimeSpan? StatedTimeLimit { get; init; }

    /// <summary>The longest <see cref="TimeLimit"/>, about 24 days.</summary>
    public static TimeSpan MaxTimeLimit { get; } = TimeSpan.FromMilliseconds(int.MaxValue);
}
