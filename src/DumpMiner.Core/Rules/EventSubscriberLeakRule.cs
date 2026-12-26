// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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

    // At most this many events, or types of other subscribers, get a line of evidence each.
    private const int MaxListed = 5;

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0100",
        Title = "Event subscribers kept alive only by the event",
        Problem = MemoryLeak,
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports at least 100 objects of one type that would be garbage if the events they subscribed to did not call "
            + "them. That is the shape of a missing unsubscribe, such as closed windows or finished requests that still "
            + "listen. An object that several events hold counts, and so does one that its own children or fields point back "
            + "to; one that anything in use references or that an async call waits for does not, and an event that only a "
            + "thread's stack holds is skipped. A lambda that captured variables stands for the object it runs for. Medium "
            + "confidence: a program can keep handler objects alive through an event on purpose. At most 5 findings, largest "
            + "first.",
        MessageFormat = CompositeFormat.Parse("{0} {1} objects are kept alive only by the event {2}, which holds at least {3} through them."),
        OtherMessageFormats = [ByTwoEvents, ByMoreEvents],
    };

    private static readonly CompositeFormat ByTwoEvents = CompositeFormat.Parse(
        "{0} {1} objects are kept alive only by the events {2} and {3}, which together hold at least {4} through them.");

    private static readonly CompositeFormat ByMoreEvents = CompositeFormat.Parse(
        "{0} {1} objects are kept alive only by the events {2}, {3} and {4} more, which together hold at least {5} through them.");

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        HeapDelegate[] delegates = [.. heap.MulticastDelegates.Where(static d => d.Invocations >= MinLeakedSubscribers && d.Root.Kind != RootKind.Stack)];
        if (delegates.Length == 0)
        {
            return new RuledOut($"No event has {Count(MinLeakedSubscribers)} or more subscribers.");
        }

        HeapDominators dominators = context.Dominators;
        ReferenceGraph graph = dominators.Graph;
        List<BusyEvent> events = BusyEvent.Of(heap, graph, delegates);
        List<Subscription> subscriptions = EventSubscribers.Read(heap, dominators, events, MinLeakedSubscribers, cancellationToken);
        IReadOnlyList<EventLeak> leaks = EventRetention.Find(
            graph.Graph, dominators.Index, graph.Size, graph.TypeNumber, new AsyncRoles(heap, graph).Of, subscriptions, MinLeakedSubscribers, MaxFindings, cancellationToken);
        return leaks.Count > 0
            ? new Detected([.. leaks.Select(l => Report(context, heap, graph, events, l))])
            : new RuledOut($"{Count(events.Count)} {(events.Count == 1 ? "event has" : "events have")} {Count(MinLeakedSubscribers)} or more subscribers, but events alone keep no {Count(MinLeakedSubscribers)} subscribers of one type alive.");
    }

    private static Finding Report(RuleContext context, HeapGraph heap, ReferenceGraph graph, List<BusyEvent> events, EventLeak leak)
    {
        string typeName = TypeName(leak.Type);
        string shortName = ShortName(typeName);
        string count = Count(leak.Subscribers.Count);
        string[] names = [.. leak.Events.Select(e => events[e.Event].Name)];

        List<string> pathIds = [];
        foreach (EventShare share in leak.Events.Take(2))
        {
            if (PathTo(heap, graph, events[share.Event], share.Example, shortName) is { } path)
            {
                pathIds.Add(context.AddEvidence(path));
            }
        }

        var first = new FirstAddresses();
        foreach (int subscriber in leak.Subscribers)
        {
            first.Add(graph.Address(subscriber));
        }

        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = names.Length == 1
                ? $"{HandlersOf(leak.Events[0])} call {count} {shortName} objects that nothing else keeps alive"
                : $"{count} {shortName} objects that only their handlers in {Count(names.Length)} events keep alive",
            Name = "subscribers-referenced-only-by-event",
            Value = leak.Subscribers.Count,
            Unit = CounterUnit.Count,
            Objects = first.Objects(context.Runtime.Heap),
        });
        string[] shareIds = names.Length == 1 ? [] :
        [
            .. leak.Events.Take(MaxListed).Select(e => context.AddEvidence(new CounterEvidence
            {
                Title = $"{HandlersOf(e)} call {(e.Subscribers == leak.Subscribers.Count ? "these objects" : $"{Count(e.Subscribers)} of these objects")}",
                Name = "handlers-of-event",
                Value = e.Handlers,
                Unit = CounterUnit.Count,
            })),
        ];
        string bytesId = context.AddEvidence(RetainedBytes(leak.Bytes, $"the {count} {shortName} subscribers of {names switch
        {
            [var only] => only,
            [var one, var two] => $"{one} and {two}",
            _ => $"{names[0]}, {names[1]} and {Count(names.Length - 2)} more events",
        }}"));
        string[] otherIds =
        [
            .. leak.Others.Take(MaxListed).Select(o => context.AddEvidence(new CounterEvidence
            {
                Title = $"{Count(o.Count)} {ShortName(TypeName(o.Type))} {(o.Count == 1 ? "subscriber" : "subscribers")} of {string.Join(", ", o.Events.Take(MaxListed).Select(e => events[e.Event].Name))} also {(o.Count == 1 ? "keeps" : "keep")} some of that memory alive",
                Name = "other-subscribers",
                Value = o.Count,
                Unit = CounterUnit.Count,
            })),
        ];

        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(leak.Bytes, heap.LiveBytes),
            GivenStackGaps(Confidence.Medium, heap.UnscannedThreads.Count),
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = typeName, EvidenceId = pathIds.FirstOrDefault() ?? countId },
                .. names.Take(2).Select((name, i) => new MessageArgument { Text = name, EvidenceId = pathIds.ElementAtOrDefault(i) ?? countId }),
                .. names.Length > 2 ? new[] { new MessageArgument { Text = Count(names.Length - 2), EvidenceId = countId } } : [],
                new MessageArgument { Text = Bytes(leak.Bytes), ExactText = ExactBytes(leak.Bytes), EvidenceId = bytesId },
            ],
            subjects: [Subject.Type(typeName), .. leak.Events.SelectMany(e => events[e.Event].Fields(heap)).Distinct()],
            evidenceIds: [.. pathIds, countId, .. shareIds, bytesId, .. otherIds, .. StackGapEvidence(context, heap)],
            messageFormat: names.Length switch { 1 => null, 2 => ByTwoEvents, _ => ByMoreEvents },
            doubt: DoubtGivenStackGaps(
                "One dump cannot show whether the program keeps the subscribers alive on purpose, as a plug-in that only listens does.",
                heap.UnscannedThreads.Count));

        string TypeName(int type) => graph.Types[type].DisplayName ?? HeapGraph.UnknownType;

        string HandlersOf(EventShare share)
        {
            BusyEvent @event = events[share.Event];
            string objects = @event.Lists.Count == 1 ? "" : $", on {Count(@event.Lists.Count)} objects,";
            return $"{Count(share.Handlers)} of the {Count(@event.Invocations)} handlers of {@event.Name}{objects}";
        }
    }

    // The chain from the root to the event's delegate, then through the handler to the subscriber: the shortest chain from
    // the root could go through another event of the same object.
    private static ObjectPathEvidence? PathTo(HeapGraph heap, ReferenceGraph graph, BusyEvent @event, Subscription example, string typeName)
    {
        HeapDelegate multicast = @event.Lists[example.List];
        return heap.FindPath(multicast.Root.Object, multicast.Address) is { } toEvent && heap.FindPath(graph.Address(example.Handler), graph.Address(example.Subscriber)) is { } toSubscriber
            ? heap.DescribePath(multicast.Root, [.. toEvent, graph.Address(example.List), .. toSubscriber], $"How {@event.Name} reaches a {typeName}")
            : null;
    }
}
