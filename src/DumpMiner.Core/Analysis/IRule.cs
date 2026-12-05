// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>A deterministic check for one kind of problem.</summary>
public interface IRule
{
    /// <summary>The rule's identity, cost and message template.</summary>
    RuleDescriptor Descriptor { get; }

    /// <summary>
    /// Looks for the problem. Create findings with <see cref="RuleContext.CreateFinding"/> and register evidence
    /// with <see cref="RuleContext.AddEvidence"/>; every evidence item added must be cited. An exception marks the
    /// rule as failed without stopping the analysis.
    /// </summary>
    RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken);
}
