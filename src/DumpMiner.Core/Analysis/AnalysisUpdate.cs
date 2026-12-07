// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>Progress of an analysis, in order: the dump opened, each rule completed, each cost stage completed, done.</summary>
public union AnalysisUpdate(DumpOpened, RuleCompleted, StageCompleted, AnalysisCompleted);

/// <summary>The dump and its runtimes were opened.</summary>
/// <param name="Dump">What the dump contains.</param>
public sealed record DumpOpened(DumpSummary Dump);

/// <summary>A rule completed, or was skipped or cancelled.</summary>
/// <param name="Run">The rule's outcome.</param>
/// <param name="Findings">The findings it reported.</param>
/// <param name="Evidence">Evidence it added, keyed by ID; evidence that an earlier rule added keeps its earlier ID.</param>
public sealed record RuleCompleted(RuleRun Run, IReadOnlyList<Finding> Findings, IReadOnlyDictionary<string, Evidence> Evidence)
{
    /// <summary>The causal links the rule reported.</summary>
    public IReadOnlyList<CausalLink> Links { get; init; } = [];

    /// <summary>How long the rule ran, in milliseconds; null when it did not run.</summary>
    public double? Ms { get; init; }

    /// <summary>The exception the rule threw, with its stack trace, when it failed; the report keeps only its message.</summary>
    public Exception? Error { get; init; }
}

/// <summary>All rules of one cost completed, so a verdict is available before more expensive rules run.</summary>
/// <param name="Cost">The cost of the rules that completed.</param>
/// <param name="Verdict">The verdict from the findings so far.</param>
public sealed record StageCompleted(RuleCost Cost, Verdict Verdict);

/// <summary>The analysis finished.</summary>
/// <param name="Report">The full report.</param>
public sealed record AnalysisCompleted(AnalysisReport Report);
