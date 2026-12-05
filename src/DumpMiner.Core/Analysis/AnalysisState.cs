// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>What completed rules have reported so far in one analysis, and the indexes they share.</summary>
internal sealed class AnalysisState(DumpSummary dump, ClrRuntime runtime, CancellationToken cancellationToken)
{
    // A failure to read the stacks is cached too, so every rule that needs them fails the same way, once.
    private readonly Lazy<ThreadStacks> _stacks = new(() => new ThreadStacks(runtime, cancellationToken), LazyThreadSafetyMode.None);

    public DumpSummary Dump { get; } = dump;

    public ClrRuntime Runtime { get; } = runtime;

    public ThreadStacks Stacks => _stacks.Value;

    public List<Finding> Findings { get; } = [];

    public List<CausalLink> Links { get; } = [];

    public OrderedDictionary<string, Evidence> Evidence { get; } = new(StringComparer.Ordinal);

    public Dictionary<Evidence, string> EvidenceIds { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Adds a completed rule's evidence and findings, whose IDs were issued in sequence from these lists.</summary>
    public void Commit(RuleContext context, IReadOnlyList<CausalLink> links)
    {
        foreach ((string id, Evidence evidence) in context.AddedEvidence)
        {
            Evidence.Add(id, evidence);
            EvidenceIds.Add(evidence, id);
        }

        Findings.AddRange(context.CreatedFindings);
        Links.AddRange(links);
    }
}
