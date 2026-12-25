// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0110: items that wait in a queue without a limit, which one part of the program fills and another empties.</summary>
internal sealed class QueueBacklogRule : IRule
{
    // Fewer items than this are large ones, not many that wait.
    private const int MinItems = 1_000;

    private const string Channels = "System.Threading.Channels.";
    private const string Dataflow = "System.Threading.Tasks.Dataflow.Internal.";
    private const string ConcurrentQueue = "System.Collections.Concurrent.ConcurrentQueue<";

    // What the holder of a ConcurrentQueue is called when the queue is a part of something else that this rule looks at,
    // or that is no queue of the program's items: the thread pool's own, and a pool's of objects to use again.
    private static readonly string[] s_parts = [Channels, "System.Collections.Concurrent.BlockingCollection<", "System.Threading.ThreadPoolWorkQueue", "Microsoft.Extensions.ObjectPool."];

    private static readonly CompositeFormat s_leftIn = CompositeFormat.Parse(
        "{0} items of type {1} are in {2}, a {3} without a limit, and keep at least {4} alive.");

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0110",
        Title = "Backlog in a queue without a limit",
        Problem = MemoryGrowth,
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports a queue that one part of the program fills and another empties, that has no limit on its length, and "
            + "whose waiting items keep a large part of the live heap alive (at least 1,000 items, 16 MiB and 10%): they come "
            + "faster than they are taken, or nothing takes them. It looks at unbounded channels, at the inputs and outputs of "
            + "dataflow blocks without a BoundedCapacity, at BlockingCollection without one, and, with low confidence, at "
            + "ConcurrentQueue, which can also be a pool of objects to use again. Medium confidence otherwise: one dump cannot "
            + "show whether the queue still grows, or is being emptied after a burst. At most 5 findings, largest first.",
        MessageFormat = CompositeFormat.Parse(
            "{0} items of type {1} wait in {2}, a {3} without a limit, and keep at least {4} alive: they come faster than they are taken, or nothing takes them."),
        OtherMessageFormats = [s_leftIn],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        HeapDominators dominators = context.Dominators;
        long threshold = SignificantBytes(heap.LiveBytes);
        List<Backlog> queues = [.. Queues(context, heap, dominators, cancellationToken)];
        Backlog[] backlogs = [.. queues.Where(q => q.Bytes >= threshold && q.Items >= MinItems).OrderByDescending(static q => q.Bytes)];
        if (backlogs.Length > 0)
        {
            using var holders = new HeapHolders(heap, dominators, cancellationToken);
            Finding[] findings =
            [
                .. backlogs
                    .Where(b => b.Kind != Unlimited.ConcurrentQueue || !holders.Of(b.Queue.Address).Any(static h => h.Referrer != 0) || !IsPart(heap, holders, b.Queue.Address))
                    .Select(b => (Backlog: b, Chain: holders.ChainTo(b.Queue.Address)))
                    .Where(static b => b.Chain is { Root.IsPassing: false })
                    .Take(MaxFindings)
                    .Select(b => Report(context, heap, b.Backlog, b.Chain!)),
            ];
            if (findings.Length > 0)
            {
                return new Detected(findings);
            }
        }

        string NoBacklog(Func<long, string> size) =>
            $"{Count(queues.Count)} {(queues.Count == 1 ? "queue has" : "queues have")} no limit, but none has {Count(MinItems)} waiting items that keep {size(threshold)} alive ({SignificantBytesReason(heap.LiveBytes, size: size)}).";
        return queues.Count == 0
            ? new RuledOut("The live heap has no unbounded channel, dataflow block or BlockingCollection, and no ConcurrentQueue.")
            : new RuledOut(NoBacklog(Bytes)) { ExactReason = NoBacklog(ExactBytes) };
    }

    private static bool IsPart(HeapGraph heap, HeapHolders holders, ulong queue) =>
        holders.Of(queue).Any(h => h.Referrer != 0 && s_parts.Any(p => heap.TypeOf(h.Referrer).StartsWith(p, StringComparison.Ordinal)));

    private static IEnumerable<Backlog> Queues(RuleContext context, HeapGraph heap, HeapDominators dominators, CancellationToken cancellationToken)
    {
        ReferenceGraph graph = dominators.Graph;
        Unlimited?[] kinds = [.. graph.Types.Select(static t => KindOf(t.DisplayName ?? ""))];
        if (!kinds.Any(static k => k is not null))
        {
            yield break;
        }

        var collections = new CollectionReader(context.Runtime.Heap);
        for (int node = graph.FirstObject; node < graph.NodeCount; node++)
        {
            if ((node & 0xFFFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (graph.TypeNumber(node) is not (>= 0 and var type) || kinds[type] is not { } kind)
            {
                continue;
            }

            ClrObject queue = heap.GetObject(graph.Address(node));
            if (IsUnlimited(queue, kind) && ItemsOf(queue, kind) is { Type: { } itemsType } items &&
                collections.Read(items.Address, itemsType, ComputedValue.Count) is { Form: ValueForm.Integer } count)
            {
                yield return new Backlog(queue, kind, (long)count.Bits, dominators.Retained(node));
            }
        }
    }

    private static Unlimited? KindOf(string type) => type switch
    {
        _ when !type.EndsWith('>') || type.Contains(">+", StringComparison.Ordinal) => null,
        _ when type.StartsWith($"{Channels}UnboundedChannel<", StringComparison.Ordinal) || type.StartsWith($"{Channels}SingleConsumerUnboundedChannel<", StringComparison.Ordinal) ||
            type.StartsWith($"{Channels}UnboundedPrioritizedChannel<", StringComparison.Ordinal) => Unlimited.Channel,
        _ when type.StartsWith($"{Dataflow}SourceCore<", StringComparison.Ordinal) || type.StartsWith($"{Dataflow}TargetCore<", StringComparison.Ordinal) => Unlimited.DataflowBlock,
        _ when type.StartsWith("System.Collections.Concurrent.BlockingCollection<", StringComparison.Ordinal) => Unlimited.BlockingCollection,
        _ when type.StartsWith(ConcurrentQueue, StringComparison.Ordinal) => Unlimited.ConcurrentQueue,
        _ => null,
    };

    // The capacity counts what waits at both ends of a dataflow block; -1 stands for no limit.
    private static bool IsUnlimited(ClrObject queue, Unlimited kind) => kind switch
    {
        Unlimited.DataflowBlock => queue.TryReadObjectField("_dataflowBlockOptions", out ClrObject options) && options.IsValid && options.TryReadField("_boundedCapacity", out int capacity) && capacity == -1,
        Unlimited.BlockingCollection => queue.TryReadField("_boundedCapacity", out int limit) && limit == -1,
        _ => true,
    };

    private static ClrObject ItemsOf(ClrObject queue, Unlimited kind) => kind switch
    {
        Unlimited.Channel => queue.TryReadObjectField("_items", out ClrObject items) ? items : default,
        Unlimited.DataflowBlock => queue.TryReadObjectField("_messages", out ClrObject messages) ? messages : default,
        Unlimited.BlockingCollection => queue.TryReadObjectField("_collection", out ClrObject collection) ? collection : default,
        _ => queue,
    };

    private static Finding Report(RuleContext context, HeapGraph heap, Backlog backlog, RootChain chain)
    {
        string typeName = backlog.Queue.Type!.DisplayName!;
        string itemType = typeName[(typeName.IndexOf('<', StringComparison.Ordinal) + 1)..^1];
        ProgramPlace? place = ProgramPlace.On(heap, chain);
        string name = place?.Name ?? $"{typeName} in {chain.Root.Name}";
        string pathId = context.AddEvidence(heap.DescribePath(chain.Root, chain.Path, $"How {chain.Root.Name} reaches the {ShortName(typeName)}"));
        string countId = context.AddEvidence(new CounterEvidence { Title = $"Items that wait in {name}", Name = "waiting-items", Value = backlog.Items, Unit = CounterUnit.Count });
        string bytesId = context.AddEvidence(RetainedBytes(backlog.Bytes, name));
        bool certain = backlog.Kind != Unlimited.ConcurrentQueue;
        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(backlog.Bytes, heap.LiveBytes),
            GivenStackGaps(certain ? Confidence.Medium : Confidence.Low, heap.UnscannedThreads.Count),
            arguments:
            [
                new MessageArgument { Text = Count(backlog.Items), EvidenceId = countId },
                new MessageArgument { Text = itemType, EvidenceId = pathId },
                new MessageArgument { Text = name, EvidenceId = pathId },
                new MessageArgument
                {
                    Text = backlog.Kind switch
                    {
                        Unlimited.Channel => "channel",
                        Unlimited.DataflowBlock => "dataflow block",
                        Unlimited.BlockingCollection => "BlockingCollection",
                        _ => "ConcurrentQueue",
                    },
                    EvidenceId = pathId,
                },
                new MessageArgument { Text = Bytes(backlog.Bytes), ExactText = ExactBytes(backlog.Bytes), EvidenceId = bytesId },
            ],
            subjects: [.. place is null ? [] : new[] { place.Subject }, .. FieldSubjects(null, chain.Root).Where(s => s != place?.Subject), Subject.Type(itemType), .. place is null ? new[] { Subject.Type(typeName) } : []],
            evidenceIds: [countId, pathId, bytesId, .. StackGapEvidence(context, heap)],
            messageFormat: certain ? null : s_leftIn,
            doubt: DoubtGivenStackGaps(
                certain
                    ? "One dump cannot show whether the queue still grows, or is being emptied after a burst."
                    : "One dump cannot show whether these items wait for something to take them, or are kept to be used again, as in a pool.",
                heap.UnscannedThreads.Count));
    }

    private enum Unlimited
    {
        Channel,
        DataflowBlock,
        BlockingCollection,
        ConcurrentQueue,
    }

    /// <param name="Queue">The channel, the end of the dataflow block, or the collection.</param>
    /// <param name="Kind">Which of them.</param>
    /// <param name="Items">How many items wait.</param>
    /// <param name="Bytes">What the queue keeps alive.</param>
    private sealed record Backlog(ClrObject Queue, Unlimited Kind, long Items, long Bytes);
}
