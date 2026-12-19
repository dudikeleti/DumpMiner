// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0100: objects that only an event's delegate keeps alive, the shape of a missing unsubscribe.</summary>
internal sealed class EventSubscriberLeakRule : IRule
{
    // Fewer subscribers of one type are not reported: a few handler objects kept only by an event can be intended.
    private const int MinLeakedSubscribers = 100;

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0100",
        Title = "Event subscribers kept alive only by the event",
        Problem = MemoryLeak,
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports at least 100 objects of one type that nothing references except the delegate of an event they "
            + "subscribed to. That is the shape of a missing unsubscribe, such as closed windows or finished requests "
            + "that still listen. A subscriber that anything else also references is not counted, and an event that "
            + "only a thread's stack holds is skipped. Medium confidence: a program can keep handler objects alive "
            + "through an event on purpose. At most 5 findings, largest first.",
        MessageFormat = CompositeFormat.Parse("{0} {1} objects are referenced only by the event {2}, which keeps at least {3} alive through them."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        List<(HeapDelegate Event, ClrType Type, Subscribers Subscribers)> leaks = [];
        int events = 0;
        foreach (HeapDelegate @event in heap.MulticastDelegates)
        {
            if (@event.Invocations < MinLeakedSubscribers || @event.Root.Kind == RootKind.Stack)
            {
                continue;
            }

            events++;
            foreach ((ClrType type, Subscribers subscribers) in LeakedSubscribers(heap, @event, cancellationToken))
            {
                if (subscribers.Count >= MinLeakedSubscribers)
                {
                    leaks.Add((@event, type, subscribers));
                }
            }
        }

        if (leaks.Count == 0)
        {
            return new RuledOut(events == 0
                ? $"No event has {Count(MinLeakedSubscribers)} or more subscribers."
                : string.Create(CultureInfo.InvariantCulture, $"{Count(events)} {(events == 1 ? "event has" : "events have")} {Count(MinLeakedSubscribers)} or more subscribers, but none has {Count(MinLeakedSubscribers)} subscribers of one type that nothing else references."));
        }

        return new Detected([.. leaks
            .OrderByDescending(static l => l.Subscribers.Bytes)
            .Take(MaxFindings)
            .Select(l => Report(context, heap, l.Event, l.Type, l.Subscribers))]);
    }

    // Subscribers that only this event references, by type: the delegate that wraps each one has no other referrer,
    // and neither has the subscriber.
    private static Dictionary<ClrType, Subscribers> LeakedSubscribers(HeapGraph heap, HeapDelegate @event, CancellationToken cancellationToken)
    {
        Dictionary<ClrType, Subscribers> leaked = [];
        foreach (ClrObject handler in ClrDelegates.Invocations(heap.GetObject(@event.Address), @event.Layout))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (heap.HasSingleReferrer(handler.Address)
                && ClrDelegates.Target(handler) is { Type: { } type } subscriber
                && heap.HasSingleReferrer(subscriber.Address))
            {
                ref Subscribers known = ref CollectionsMarshal.GetValueRefOrAddDefault(leaked, type, out bool exists);
                known = exists
                    ? known with { Count = known.Count + 1, Bytes = known.Bytes + heap.RetainedBytes(handler.Address) }
                    : new Subscribers(1, heap.RetainedBytes(handler.Address), subscriber.Address, new FirstAddresses());
                known.First.Add(subscriber.Address);
            }
        }

        return leaked;
    }

    private static Finding Report(RuleContext context, HeapGraph heap, HeapDelegate @event, ClrType type, Subscribers subscribers)
    {
        HeapRoot root = @event.Root;
        string? field = HolderField(heap, root, @event.Address, @event.Referrer);
        string eventName = field ?? $"{heap.GetObject(@event.Address).Type?.DisplayName} in {root.Name}";
        string typeName = type.DisplayName ?? HeapGraph.UnknownType;
        string subscribersName = $"the {Count(subscribers.Count)} {ShortName(typeName)} subscribers of {eventName}";

        ObjectPathEvidence? path = PathFromRoot(heap, root, subscribers.Sample, $"How {root.Name} reaches a {ShortName(typeName)}");
        string? pathId = path is null ? null : context.AddEvidence(path);
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Count(subscribers.Count)} of the {Count(@event.Invocations)} subscribers of {eventName} are {ShortName(typeName)} objects that nothing else references",
            Name = "subscribers-referenced-only-by-event",
            Value = subscribers.Count,
            Unit = CounterUnit.Count,
            Objects = subscribers.First.Objects(context.Runtime.Heap),
        });
        string bytesId = context.AddEvidence(RetainedBytes(subscribers.Bytes, subscribersName));

        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(subscribers.Bytes, heap.LiveBytes),
            GivenStackGaps(Confidence.Medium, heap.UnscannedThreads.Count),
            arguments:
            [
                new MessageArgument { Text = Count(subscribers.Count), EvidenceId = countId },
                new MessageArgument { Text = typeName, EvidenceId = pathId ?? countId },
                new MessageArgument { Text = eventName, EvidenceId = pathId ?? countId },
                new MessageArgument { Text = Bytes(subscribers.Bytes), ExactText = ExactBytes(subscribers.Bytes), EvidenceId = bytesId },
            ],
            subjects: [Subject.Type(typeName), .. FieldSubjects(field, root)],
            evidenceIds: [.. pathId is null ? [countId, bytesId] : new[] { pathId, countId, bytesId }, .. StackGapEvidence(context, heap)],
            doubt: DoubtGivenStackGaps(
                "One dump cannot show whether the program keeps the subscribers alive on purpose, as a plug-in that only listens does.",
                heap.UnscannedThreads.Count));
    }

    /// <param name="Count">Subscribers of one type that only the event references.</param>
    /// <param name="Bytes">What they keep alive, with their delegates.</param>
    /// <param name="Sample">One of them, for the reference chain.</param>
    /// <param name="First">The first of them by address, for the evidence.</param>
    private readonly record struct Subscribers(long Count, long Bytes, ulong Sample, FirstAddresses First);
}
