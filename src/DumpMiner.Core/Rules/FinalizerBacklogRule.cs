// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0103: many objects wait for the finalizer thread, so their memory cannot be reclaimed.</summary>
internal sealed class FinalizerBacklogRule : IRule
{
    // A shorter queue is normal right after a garbage collection.
    private const int MinQueued = 1_000;

    private const int HighQueued = 100_000;
    private const int MaxTypes = 3;
    private const int CancellationInterval = 4096;

    // Besides the most common type, a type with a smaller share of the queue, in percent, is not named.
    private const int MinTypePercent = 10;

    // A finding of this problem, a blocked finalizer thread, explains the backlog.
    private const string BlockedFinalizer = "blocked-finalizer";

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0103",
        Title = "Finalization queue backlog",
        Problem = "finalizer-backlog",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports 1,000 or more objects that are ready for finalization and still wait for the finalizer thread. "
            + "Their memory, and everything they reference, cannot be reclaimed until their finalizers run. A healthy "
            + "process drains the queue soon after each garbage collection, so a long queue means the finalizer thread "
            + "is blocked or slower than the rate at which finalizable objects die. When a blocked-finalizer finding "
            + "exists, the backlog is linked to it as its effect.",
        MessageFormat = CompositeFormat.Parse("{0} objects are waiting for the finalizer thread; the most common type is {1}."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        ClrHeap heap = context.Runtime.Heap;
        long queued = 0;
        Dictionary<string, long> byType = new(StringComparer.Ordinal);
        foreach (ClrRoot root in heap.EnumerateFinalizerRoots())
        {
            if (++queued % CancellationInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            CollectionsMarshal.GetValueRefOrAddDefault(byType, root.Object.Type?.Name ?? HeapGraph.UnknownType, out _)++;
        }

        if (queued < MinQueued)
        {
            return new RuledOut(string.Create(CultureInfo.InvariantCulture, $"{Count(queued)} objects are ready for finalization; a backlog starts at {Count(MinQueued)}."));
        }

        List<KeyValuePair<string, long>> types = [.. byType
            .OrderByDescending(static t => t.Value)
            .ThenBy(static t => t.Key, StringComparer.Ordinal)
            .Where((t, i) => i == 0 || t.Value * 100 >= queued * MinTypePercent)
            .Take(MaxTypes)];

        string queueId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Count(queued)} objects ready for finalization",
            Name = "finalization-queue-length",
            Value = queued,
            Unit = CounterUnit.Count,
        });
        List<string> typeIds = [.. types.Select(t => context.AddEvidence(new CounterEvidence
        {
            Title = $"{Count(t.Value)} {t.Key} objects ready for finalization",
            Name = "finalization-queue-objects",
            Value = t.Value,
            Unit = CounterUnit.Count,
        }))];

        Finding? blocked = context.PriorFindings.FirstOrDefault(static f => f.Problem == BlockedFinalizer);
        Finding backlog = context.CreateFinding(
            blocked is null ? FindingRole.Symptom : FindingRole.Mechanism,
            queued >= HighQueued ? Severity.High : Severity.Medium,
            Confidence.High,
            arguments:
            [
                new MessageArgument { Text = Count(queued), EvidenceId = queueId },
                new MessageArgument { Text = types[0].Key, EvidenceId = typeIds[0] },
            ],
            subjects: [.. types.Where(static t => t.Key != HeapGraph.UnknownType).Select(static t => Subject.Type(t.Key))],
            evidenceIds: [queueId, .. typeIds]);

        return new Detected([backlog])
        {
            Links = blocked is null ? [] : [new CausalLink { From = blocked.Id, To = backlog.Id, Relation = CausalRelation.Causes }],
        };
    }
}
