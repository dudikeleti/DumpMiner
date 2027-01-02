// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// Channels that a table of the program still fills though the code that read them is over, as when each browser that
/// listens to a stream of events has a channel, and those of the browsers that left stay in the table. A channel with items
/// is either about to be read, by code that holds it, or left behind; what tells that each should have a reader of its own
/// is the others of its kind, for which one waits. An empty channel can have a reader that starts with its first item, so
/// those count only next to ones with items.
/// </summary>
internal static class ChannelsLeftBehind
{
    public static readonly CompositeFormat Message = CompositeFormat.Parse(
        "{0} channels in {1} have no reader, and only {2} keeps them alive, while {3} one: the code that read them has ended.");

    public static readonly CompositeFormat MessageInTable = CompositeFormat.Parse(
        "{0} channels in {1} have no reader, while {2} one: the code that read them has ended.");

    // How many objects of the program are, at most, between a channel and the table that keeps it.
    private const int MaxSteps = 3;

    // The channels whose table is looked up, at most, to find the one that keeps the most.
    private const int MaxPlaced = 64;

    /// <summary>The findings, for each kind of channel of which at least <paramref name="minChannels"/> with items are left behind.</summary>
    public static IEnumerable<Finding> Find(RuleContext context, int minChannels, CancellationToken cancellationToken)
    {
        HeapGraph heap = context.Heap;
        HeapDominators dominators = context.Dominators;
        ReferenceGraph graph = dominators.Graph;
        bool[] isChannel = [.. graph.Types.Select(static t => t.DisplayName is { } name && ClrChannels.IsChannel(name))];
        if (!isChannel.Contains(true))
        {
            yield break;
        }

        List<ClrObject> channels = [];
        for (int node = graph.FirstObject; node < graph.NodeCount; node++)
        {
            if (graph.TypeNumber(node) is >= 0 and var type && isChannel[type])
            {
                channels.Add(heap.GetObject(graph.Address(node)));
            }
        }

        if (channels.Count <= minChannels)
        {
            yield break;
        }

        var collections = new CollectionReader(context.Runtime.Heap);
        using var holders = new HeapHolders(heap, dominators, cancellationToken);
        Dictionary<string, List<Left>> left = [];
        Dictionary<string, int> read = [];
        foreach (ClrObject channel in channels)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ClrChannels.IsCompleted(channel))
            {
                continue;
            }

            if (ClrChannels.HasWaitingReader(channel))
            {
                string kind = Walk(heap, holders, channel).Field ?? channel.Type!.DisplayName!;
                read[kind] = read.GetValueOrDefault(kind) + 1;
            }
            else if (Walk(heap, holders, channel) is { Table: not 0 } way)
            {
                string kind = way.Field ?? channel.Type!.DisplayName!;
                if (!left.TryGetValue(kind, out List<Left>? all))
                {
                    left.Add(kind, all = []);
                }

                all.Add(new Left(channel.Address, way, Items(channel, collections)));
            }
        }

        foreach ((string kind, List<Left> all) in left.OrderByDescending(static g => g.Value.Count).ThenBy(static g => g.Key, StringComparer.Ordinal))
        {
            if (all.Count(static l => l.Items > 0) < minChannels || !read.TryGetValue(kind, out int others))
            {
                continue;
            }

            var table = all.Take(MaxPlaced)
                .Select(l => (Left: l, Chain: holders.ChainTo(l.Way.Table)))
                .Where(static l => l.Chain is { Root.IsPassing: false })
                .Select(l => (l.Left, Chain: l.Chain!, Place: ProgramPlace.On(heap, l.Chain!)))
                .Where(static l => l.Place is not null)
                .GroupBy(static l => l.Place!)
                .OrderByDescending(static g => g.Count()).ThenBy(static g => g.Key.Name, StringComparer.Ordinal)
                .FirstOrDefault();
            if (table is not null)
            {
                yield return Report(context, all, others, table.Key, table.First().Chain, table.First().Left);
            }
        }
    }

    private static Finding Report(RuleContext context, List<Left> channels, int others, ProgramPlace table, RootChain chain, Left example)
    {
        HeapGraph heap = context.Heap;
        HeapDominators dominators = context.Dominators;
        string count = Count(channels.Count);
        var first = new FirstAddresses();
        foreach (Left channel in channels)
        {
            first.Add(channel.Channel);
        }

        string name = example.Way.Field ?? table.Name;
        string pathId = context.AddEvidence(heap.DescribePath(chain.Root, [.. chain.Path, example.Way.Held], $"How {table.Name} keeps one of them"));
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{count} channels in {name} that no async call, thread or callback holds",
            Name = "channels-without-a-reader",
            Value = channels.Count,
            Unit = CounterUnit.Count,
            Objects = first.Objects(context.Runtime.Heap),
        });
        string itemsId = context.AddEvidence(new CounterEvidence
        {
            Title = $"Items that wait in {Count(channels.Count(static c => c.Items > 0))} of the {count} channels",
            Name = "waiting-items",
            Value = channels.Sum(static c => c.Items),
            Unit = CounterUnit.Count,
        });
        string othersId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{RuleSupport.Count(others, "channel", "channels")} in {name} for which a reader waits",
            Name = "channels-with-a-reader",
            Value = others,
            Unit = CounterUnit.Count,
        });
        long bytes = channels.DistinctBy(static c => c.Way.Held).Sum(c => dominators.Retained(dominators.Graph.NodeOf(c.Way.Held)));
        string bytesId = context.AddEvidence(RetainedBytes(bytes, $"the {count} channels and what holds each"));
        var readers = new MessageArgument { Text = others == 1 ? "1 other has" : $"{Count(others)} others have", EvidenceId = othersId };
        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(bytes, heap.LiveBytes),
            Confidence.Low,
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = name, EvidenceId = example.Way.Field is null ? pathId : countId },
                .. example.Way.Field is null ? [] : new[] { new MessageArgument { Text = table.Name, EvidenceId = pathId } },
                readers,
            ],
            subjects: [table.Subject, .. example.Way.Field is { } field ? new[] { Subject.Field(field), Subject.Type(heap.TypeOf(example.Way.Held)) }.Distinct() : []],
            evidenceIds: [countId, othersId, pathId, itemsId, bytesId, .. StackGapEvidence(context, heap)],
            messageFormat: example.Way.Field is null ? MessageInTable : Message,
            doubt: "A reader that asks for the items now and then, as a client that polls does, holds no channel between its requests; one dump cannot show when each was read last.");
    }

    private static long Items(ClrObject channel, CollectionReader collections) =>
        channel.TryReadObjectField("_items", out ClrObject items) && items is { IsValid: true, Type: { } type } && collections.Read(items.Address, type, ComputedValue.Count) is { Form: ValueForm.Integer } count
            ? (long)count.Bits
            : 0;

    // From the channel back to what references it, through the objects of the program that have it, up to the first table.
    private static Way Walk(HeapGraph heap, HeapHolders holders, ClrObject channel)
    {
        ulong[] near = [channel.Address, .. ClrChannels.Ends(channel).Select(static e => e.Address)];
        string? field = near.SelectMany(holders.Of).Select(static h => h.Field).FirstOrDefault(ProgramPlace.IsProgramField);
        (ulong Part, ulong Held) table = default;

        // A channel's own parts, such as a delegate to one of its methods, point back to it.
        HashSet<ulong> seen = [.. near, .. channel.EnumerateReferenceAddresses(carefully: true, considerDependantHandles: false)];
        for (int step = 0; near.Length > 0; step++)
        {
            List<ulong> further = [];
            foreach (ulong address in near)
            {
                foreach ((GraphRoot? root, ulong referrer) in holders.ReferrersOf(address))
                {
                    if (root is not null)
                    {
                        return new Way(field, 0, 0);
                    }

                    if (!seen.Add(referrer))
                    {
                        continue;
                    }

                    ClrObject obj = heap.GetObject(referrer);
                    string name = heap.TypeOf(referrer);
                    if (obj.IsArray || name.StartsWith("System.Collections.", StringComparison.Ordinal))
                    {
                        table = table.Part == 0 ? (referrer, address) : table;
                    }
                    else if (obj.Type is { } type && ClrTasks.IsProgramMethod(name) && !ClrTasks.IsTask(type) && !AsyncHangRule.IsCode(obj, type) && step < MaxSteps)
                    {
                        further.Add(referrer);
                    }
                    else if (!ClrChannels.IsOperation(name))
                    {
                        return new Way(field, 0, 0);
                    }
                }
            }

            near = [.. further];
        }

        return new Way(field, table.Part, table.Held);
    }

    /// <param name="Field">The field of an object of the program that holds the channel or one of its ends; null when only a table does.</param>
    /// <param name="Table">A part of the table that keeps the channel; 0 when something that can run may hold the channel too, or when none was met.</param>
    /// <param name="Held">What the table references: the channel, one of its ends, or the object of the program that has it.</param>
    private readonly record struct Way(string? Field, ulong Table, ulong Held);

    private sealed record Left(ulong Channel, Way Way, long Items);
}
