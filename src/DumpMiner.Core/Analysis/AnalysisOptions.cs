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
}
