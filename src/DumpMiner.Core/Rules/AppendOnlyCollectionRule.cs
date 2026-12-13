// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0101: a large collection that nothing was ever removed from, the shape of a cache without eviction.</summary>
internal sealed class AppendOnlyCollectionRule : IRule
{
    // The item type is the most common type among this many items.
    private const int ItemSample = 10_000;

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0101",
        Title = "Collection that only grows",
        Problem = MemoryGrowth,
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports a List, Dictionary, HashSet, Queue or Stack that keeps a large part of the live heap alive "
            + "(at least 16 MiB and 10%) and that nothing was ever removed from: its modification counter equals its "
            + "count, so every change added one item. That is the shape of a cache without eviction or a registry that "
            + "is never cleaned. A collection that only a thread's stack holds is work in progress and is skipped. "
            + "Medium confidence: a collection whose keys are limited, such as one entry per customer, stops growing on "
            + "its own, and a single dump cannot show how fast it grows. At most 5 findings, largest first.",
        MessageFormat = CompositeFormat.Parse("Nothing was ever removed from {0}: it holds all {1} items added to it, most often {2}, and keeps at least {3} alive."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        long threshold = SignificantBytes(heap.LiveBytes);
        List<(HeapCollection Collection, HeapRetention Retention)> growing = [];
        int appendOnly = 0;
        foreach (HeapCollection collection in heap.Collections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!collection.History.NothingRemoved || collection.Root.Kind == RootKind.Stack)
            {
                continue;
            }

            appendOnly++;
            if (heap.RetainedBytes(collection.Address) >= threshold)
            {
                growing.Add((collection, heap.Retained(collection.Address)));
            }
        }

        if (growing.Count == 0)
        {
            return new RuledOut(appendOnly == 0
                ? string.Create(CultureInfo.InvariantCulture, $"Every collection with {HeapGraph.MinContainerItems} or more items has a modification counter different from its item count.")
                : string.Create(CultureInfo.InvariantCulture, $"{Count(appendOnly)} {(appendOnly == 1 ? "collection" : "collections")} never had an item removed, but none keeps {Bytes(threshold)} alive ({SignificantBytesReason(heap.LiveBytes)})."));
        }

        return new Detected([.. growing
            .OrderByDescending(static g => g.Retention.Bytes)
            .Take(MaxFindings)
            .Select(g => Report(context, heap, g.Collection, g.Retention))]);
    }

    private static Finding Report(RuleContext context, HeapGraph heap, HeapCollection collection, HeapRetention retention)
    {
        HeapRoot root = collection.Root;
        ClrObject obj = heap.GetObject(collection.Address);
        string typeName = obj.Type?.Name ?? HeapGraph.UnknownType;
        string? field = HolderField(heap, root, collection.Address, collection.Referrer);
        string name = field ?? $"{typeName} in {root.Name}";
        string? itemType = ClrCollections.MostCommonItemType(obj, collection.Layout, ItemSample);

        ObjectPathEvidence? path = PathFromRoot(heap, root, collection.Address, $"How {root.Name} reaches the {ShortName(typeName)}");
        string? pathId = path is null ? null : context.AddEvidence(path);
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = string.Create(CultureInfo.InvariantCulture, $"{name} holds {Count(collection.History.Count)} items and its modification counter is {Count(collection.History.Version)}: every change added an item"),
            Name = "collection-items",
            Value = collection.History.Count,
            Unit = CounterUnit.Count,
        });
        string bytesId = context.AddEvidence(RetainedBytes(retention.Bytes, name));

        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(retention.Bytes, heap.LiveBytes),
            GivenStackGaps(Confidence.Medium, heap.UnscannedThreads.Count),
            arguments:
            [
                new MessageArgument { Text = name, EvidenceId = pathId ?? countId },
                new MessageArgument { Text = Count(collection.History.Count), EvidenceId = countId },
                new MessageArgument { Text = itemType ?? HeapGraph.UnknownType, EvidenceId = pathId ?? countId },
                new MessageArgument { Text = Bytes(retention.Bytes), EvidenceId = bytesId },
            ],
            subjects: [.. FieldSubjects(field, root), .. itemType is null ? [] : new[] { Subject.Type(itemType) }],
            evidenceIds: [.. pathId is null ? [countId, bytesId] : new[] { pathId, countId, bytesId }, .. StackGapEvidence(context, heap)],
            doubt: DoubtGivenStackGaps(
                "One dump cannot show whether the collection is meant to keep everything, as a table filled once at startup is, or how fast it grows.",
                heap.UnscannedThreads.Count));
    }
}
