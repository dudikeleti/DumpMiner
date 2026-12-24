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

    private const string ChangeTrackerNamespace = "Microsoft.EntityFrameworkCore.ChangeTracking.Internal.";

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0101",
        Title = "Collection that only grows",
        Problem = MemoryGrowth,
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports a List, Dictionary, HashSet, Queue, Stack or LinkedList that keeps a large part of the live heap alive "
            + "(at least 16 MiB and 10%) and that nothing was ever removed from: its modification counter equals its "
            + "count, so every change added one item. That is the shape of a cache without eviction or a registry that "
            + "is never cleaned. When other collections hold the same items, as the index and the list of a "
            + "least-recently-used cache do, neither keeps them alive alone: the finding then names them and counts what "
            + "they keep alive together, leaving out references from threads' stacks, which hold an object only while a "
            + "method uses it. A collection that only a thread's stack holds is work in progress and is skipped, "
            + "and so are the maps of Entity Framework Core's change tracker: they grow as long as their context lives, "
            + "and DM0108 reports a context that lives too long. A collection that a memory-leak finding already names as "
            + "what its objects are subscribed to is not reported again: the check cites that finding instead. "
            + "Medium confidence: a collection whose keys are limited, such as one entry per customer, stops growing on "
            + "its own, and a single dump cannot show how fast it grows. At most 5 findings, largest first.",
        MessageFormat = CompositeFormat.Parse("Nothing was ever removed from {0}: it holds all {1} items added to it, most often {2}, and keeps at least {3} alive."),
        OtherMessageFormats = [WithCoHolder, WithCoHolders],
    };

    /// <summary>For a collection whose items another collection also holds, so that neither keeps them alive alone.</summary>
    private static readonly CompositeFormat WithCoHolder = CompositeFormat.Parse(
        "Nothing was ever removed from {0}: it holds all {1} items added to it, most often {2}, and with {3}, which also holds them, keeps at least {4} alive.");

    /// <summary>For a collection whose items several other collections also hold.</summary>
    private static readonly CompositeFormat WithCoHolders = CompositeFormat.Parse(
        "Nothing was ever removed from {0}: it holds all {1} items added to it, most often {2}, and with {3} and {4} more collections that also hold them, keeps at least {5} alive.");

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        long threshold = SignificantBytes(heap.LiveBytes);
        List<HeapCollection> nothingRemoved = [.. heap.Collections.Where(static c => c.History.NothingRemoved && c.Root.Kind != RootKind.Stack)];
        List<HeapCollection> appendOnly = [.. nothingRemoved.Where(c => !InChangeTracker(heap, c))];
        List<Growth> growing = appendOnly.Count == 0 ? [] : [.. Growing(context, heap, appendOnly, threshold, cancellationToken)];

        if (growing.Count == 0)
        {
            string TooSmall(Func<long, string> size) => string.Create(
                CultureInfo.InvariantCulture,
                $"{Count(appendOnly.Count)} {(appendOnly.Count == 1 ? "collection" : "collections")} never had an item removed, but none keeps {size(threshold)} alive, alone or with the other collections that hold its items ({SignificantBytesReason(heap.LiveBytes, size: size)}).");
            return appendOnly.Count == 0
                ? new RuledOut(nothingRemoved.Count == 0
                    ? string.Create(CultureInfo.InvariantCulture, $"Every collection with {HeapGraph.MinContainerItems} or more items has a modification counter different from its item count.")
                    : string.Create(CultureInfo.InvariantCulture, $"The only {(nothingRemoved.Count == 1 ? "collection" : $"{Count(nothingRemoved.Count)} collections")} that never had an item removed {(nothingRemoved.Count == 1 ? "is a map" : "are maps")} of Entity Framework Core's change tracker, which DM0108 checks through the context."))
                : new RuledOut(TooSmall(Bytes)) { ExactReason = TooSmall(ExactBytes) };
        }

        // A collection that a larger finding names as holding the same items is not reported again, nor one that a leak
        // names as the list its objects are subscribed to.
        Dictionary<string, string> leaks = new(StringComparer.Ordinal);
        foreach (Finding leak in context.PriorFindings.Where(static f => f.Problem == MemoryLeak))
        {
            foreach (Subject field in leak.Subjects.Where(static s => s.Kind == SubjectKind.Field))
            {
                leaks.TryAdd(field.Id, leak.Id);
            }
        }

        HashSet<ulong> named = [];
        List<Growth> reported = [];
        List<string> notes = [];
        List<string> cited = [];
        foreach (Growth growth in growing.OrderByDescending(static g => g.Bytes))
        {
            string? field = Describe(heap, growth.Collection).Field ?? (growth.Collection.Root.IsField ? growth.Collection.Root.Name : null);
            if (field is not null && leaks.TryGetValue(field, out string? leak))
            {
                notes.Add($"Nothing was ever removed from {field}, which {leak} already reports.");
                cited.Add(leak);
                continue;
            }

            if (reported.Count == MaxFindings || !named.Add(growth.Collection.Address))
            {
                continue;
            }

            named.UnionWith(growth.CoHolders.Select(static c => c.Address));
            reported.Add(growth);
        }

        return new Detected([.. reported.Select(g => Report(context, heap, g))]) { ReportedBy = [.. cited.Distinct()], Note = cited.Count > 0 ? string.Join(" ", notes.Distinct()) : null };
    }

    // Entity Framework Core's change tracker keeps every entity a context tracks in maps that only grow while the context
    // lives: what grows is the context's life, which DM0108 reports, not a collection the program can bound.
    private static bool InChangeTracker(HeapGraph heap, HeapCollection collection) =>
        collection.Referrer != 0 && heap.GetObject(collection.Referrer).Type?.DisplayName?.StartsWith(ChangeTrackerNamespace, StringComparison.Ordinal) == true;

    // What each collection keeps alive by itself comes from the dominator tree, which DM0102 shares; for one that keeps
    // too little alive alone, what it keeps alive with the other collections that hold its items comes from a walk that
    // does not enter any collection a thread's stack does not hold, nor any thread's stack: a stack holds an object only
    // while a method uses it, and one node of a linked list there, or a value left from earlier work that points to
    // one, would reach every item of the list.
    private static IEnumerable<Growth> Growing(RuleContext context, HeapGraph heap, List<HeapCollection> candidates, long threshold, CancellationToken cancellationToken)
    {
        HeapDominators dominators = context.Dominators;
        ReferenceGraph graph = dominators.Graph;
        Dictionary<int, HeapCollection> holders = [];
        foreach (HeapCollection collection in heap.Collections)
        {
            if (collection.Root.Kind != RootKind.Stack && graph.NodeOf(collection.Address) is >= 0 and var node)
            {
                holders.TryAdd(node, collection);
            }
        }

        JointRetention? joint = null;
        foreach (HeapCollection candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (graph.NodeOf(candidate.Address) is not (>= 0 and var node))
            {
                continue;
            }

            if (dominators.Retained(node) is var alone && alone >= threshold)
            {
                yield return new Growth(candidate, alone, []);
            }
            else if ((joint ??= JointRetention.Compute(graph.Graph, dominators.Index, graph.Size, holders.Keys, StackRoots(graph), cancellationToken)).Measure(node, threshold, cancellationToken) is { } holding)
            {
                yield return new Growth(FromOutside(candidate, node), holding.Bytes, [.. holding.CoHolders
                    .OrderByDescending(dominators.Retained)
                    .ThenBy(static n => n)
                    .Select(n => FromOutside(holders[n], n))]);
            }
        }

        // The marking may first reach a collection through the items of another, such as a linked list through the
        // nodes an index references: it is named instead by the root or field that references it from outside every
        // collection, and the root that alone leads there, if any.
        HeapCollection FromOutside(HeapCollection collection, int node)
        {
            int referrer = joint!.Referrer(node);
            if (graph.Root(referrer) is { } root)
            {
                return collection with { Root = new HeapRoot(root.Kind, root.Name, collection.Address), Referrer = 0 };
            }

            if (!graph.IsObject(referrer))
            {
                return collection;
            }

            int dominator = referrer;
            while (graph.IsObject(dominator))
            {
                dominator = dominators.Index.Dominator(dominator);
            }

            return collection with
            {
                Root = graph.Root(dominator) is { Kind: not (RootKind.Stack or RootKind.FinalizerQueue) } holder ? new HeapRoot(holder.Kind, holder.Name, holder.Object) : collection.Root,
                Referrer = graph.Address(referrer),
            };
        }
    }

    private static IEnumerable<int> StackRoots(ReferenceGraph graph) =>
        Enumerable.Range(ReferenceGraph.VirtualRoot + 1, graph.Roots.Count).Where(node => graph.Root(node)!.Kind == RootKind.Stack);

    private static Finding Report(RuleContext context, HeapGraph heap, Growth growth)
    {
        HeapCollection collection = growth.Collection;
        Held holder = Describe(heap, collection);
        ClrObject obj = heap.GetObject(collection.Address);
        string? itemType = ClrCollections.MostCommonItemType(obj, collection.Layout, ItemSample);

        ObjectPathEvidence? path = PathFromRoot(heap, collection.Root, collection.Address, $"How {collection.Root.Name} reaches the {ShortName(holder.TypeName)}");
        string? pathId = path is null ? null : context.AddEvidence(path);
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = string.Create(CultureInfo.InvariantCulture, $"{holder.Name} holds {Count(collection.History.Count)} items and its modification counter is {Count(collection.History.Version)}: every change added an item"),
            Name = "collection-items",
            Value = collection.History.Count,
            Unit = CounterUnit.Count,
        });

        List<(Held Holder, string EvidenceId)> coHolders = [];
        foreach (HeapCollection other in growth.CoHolders)
        {
            Held coHolder = Describe(heap, other);
            ObjectPathEvidence? coPath = PathFromRoot(heap, other.Root, other.Address, $"How {other.Root.Name} reaches the {ShortName(coHolder.TypeName)}, which also holds the items of {holder.Name}");
            coHolders.Add((coHolder, coPath is null ? countId : context.AddEvidence(coPath)));
        }

        CounterEvidence retained = RetainedBytes(growth.Bytes, holder.Name);
        string bytesId = context.AddEvidence(coHolders switch
        {
            [] => retained,
            [var only] => retained with
            {
                Title = $"At least {Bytes(growth.Bytes)} kept alive by {holder.Name} and {only.Holder.Name} together",
                ExactTitle = $"At least {ExactBytes(growth.Bytes)} kept alive by {holder.Name} and {only.Holder.Name} together",
            },
            [var first, ..] => retained with
            {
                Title = string.Create(CultureInfo.InvariantCulture, $"At least {Bytes(growth.Bytes)} kept alive by {holder.Name}, {first.Holder.Name} and {Count(coHolders.Count - 1)} more collections together"),
                ExactTitle = string.Create(CultureInfo.InvariantCulture, $"At least {ExactBytes(growth.Bytes)} kept alive by {holder.Name}, {first.Holder.Name} and {Count(coHolders.Count - 1)} more collections together"),
            },
        });

        List<MessageArgument> arguments =
        [
            new MessageArgument { Text = holder.Name, EvidenceId = pathId ?? countId },
            new MessageArgument { Text = Count(collection.History.Count), EvidenceId = countId },
            new MessageArgument { Text = itemType ?? HeapGraph.UnknownType, EvidenceId = pathId ?? countId },
        ];
        CompositeFormat? format = null;
        string? othersId = null;
        if (coHolders is [var largest, ..])
        {
            arguments.Add(new MessageArgument { Text = largest.Holder.Name, EvidenceId = largest.EvidenceId });
            format = WithCoHolder;
            if (coHolders.Count > 1)
            {
                othersId = context.AddEvidence(new CounterEvidence
                {
                    Title = string.Create(CultureInfo.InvariantCulture, $"{Count(coHolders.Count - 1)} more collections also hold the items of {holder.Name}: {string.Join(", ", coHolders.Skip(1).Select(static c => c.Holder.Name))}"),
                    Name = "more-co-holders",
                    Value = coHolders.Count - 1,
                    Unit = CounterUnit.Count,
                });
                arguments.Add(new MessageArgument { Text = Count(coHolders.Count - 1), EvidenceId = othersId });
                format = WithCoHolders;
            }
        }

        arguments.Add(new MessageArgument { Text = Bytes(growth.Bytes), ExactText = ExactBytes(growth.Bytes), EvidenceId = bytesId });

        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(growth.Bytes, heap.LiveBytes),
            GivenStackGaps(Confidence.Medium, heap.UnscannedThreads.Count),
            arguments: arguments,
            subjects:
            [
                .. FieldSubjects(holder.Field, collection.Root)
                    .Concat(growth.CoHolders.Zip(coHolders).SelectMany(static c => FieldSubjects(c.Second.Holder.Field, c.First.Root)))
                    .Distinct(),
                .. itemType is null ? [] : new[] { Subject.Type(itemType) },
            ],
            evidenceIds:
            [
                .. pathId is null ? [countId] : new[] { pathId, countId },
                .. coHolders.Select(static c => c.EvidenceId).Where(id => id != countId),
                .. othersId is null ? [] : new[] { othersId },
                bytesId,
                .. StackGapEvidence(context, heap),
            ],
            messageFormat: format,
            doubt: DoubtGivenStackGaps(
                "One dump cannot show whether the collection is meant to keep everything, as a table filled once at startup is, or how fast it grows.",
                heap.UnscannedThreads.Count));
    }

    // How a finding names a collection: by the field that holds it, else by its type and root.
    private static Held Describe(HeapGraph heap, HeapCollection collection)
    {
        string typeName = heap.GetObject(collection.Address).Type?.DisplayName ?? HeapGraph.UnknownType;
        string? field = HolderField(heap, collection.Root, collection.Address, collection.Referrer);
        return new Held(field ?? $"{typeName} in {collection.Root.Name}", field, typeName);
    }

    /// <param name="Collection">A collection nothing was ever removed from.</param>
    /// <param name="Bytes">What it keeps alive, alone or with <paramref name="CoHolders"/>.</param>
    /// <param name="CoHolders">The other collections that hold its items too, the one that keeps the most alive alone first; empty when it keeps them alive alone.</param>
    private sealed record Growth(HeapCollection Collection, long Bytes, IReadOnlyList<HeapCollection> CoHolders);

    private readonly record struct Held(string Name, string? Field, string TypeName);
}
