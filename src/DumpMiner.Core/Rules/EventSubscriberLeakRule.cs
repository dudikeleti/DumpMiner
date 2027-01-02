// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0100: objects that only their subscriptions keep alive, to an event or a cancellation token: the shape of a missing unsubscribe.</summary>
internal sealed class EventSubscriberLeakRule : IRule
{
    // Fewer subscribers of one type are not reported: a few handler objects kept only by an event can be intended.
    private const int MinLeakedSubscribers = 100;

    // So few are reported when they keep a large part of the heap alive.
    private const int MinLargeSubscribers = 10;

    // At most this many events, or types of other subscribers, get a line of evidence each.
    private const int MaxListed = 5;

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0100",
        Title = "Subscribers kept alive only by their subscriptions",
        Problem = MemoryLeak,
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Libraries = ["System.Reactive.dll"],
        Description =
            "Reports at least 100 objects of one type that would be garbage if what they subscribed to did not call "
            + "them. That is the shape of a missing unsubscribe, such as closed windows or finished requests that still "
            + "listen. Ten are enough when only events keep them and they hold at least 16 MiB and 10% of the live heap, and an event "
            + "that many objects have, such as one of each open document, counts as one. Besides events, it looks at callbacks registered with a cancellation token, waits registered with the "
            + "thread pool, observers of an Rx subject, recipients of a messenger, and collections of handlers or of objects of "
            + "a library that each have one, such as the instruments of a meter. An object that several subscriptions hold "
            + "counts, and so does one that its own children or fields point back to; one that anything in use references or "
            + "that an async call waits for does not, and an event that only a thread's stack holds is skipped. A lambda that "
            + "captured variables stands for the object it runs for. A collection whose name does not say that it has handlers "
            + "counts only when it keeps at least 16 MiB and 10% of the live heap alive this way. Objects of the program that only GC "
            + "handles keep alive, which the program has to free, are reported in the same way, 1,000 of them whatever they hold. Medium confidence: a program can "
            + "keep handler objects alive on purpose. With low confidence, it also reports channels of one kind that have no "
            + "reader and that only a table keeps, 100 or more of them with items, while others of the kind have a reader that waits: the "
            + "code that read them is over, as when a browser that listened to events has left. At most 5 findings, largest first.",
        MessageFormat = CompositeFormat.Parse("{0} {1} objects are kept alive only by the event {2}, which holds at least {3} through them."),
        OtherMessageFormats = [ByTwoEvents, ByMoreEvents, ByOneSubscription, ByTwoSubscriptions, ByMoreSubscriptions, ChannelsLeftBehind.Message, ChannelsLeftBehind.MessageInTable, UnfreedHandles.Message],
    };

    private static readonly CompositeFormat ByTwoEvents = CompositeFormat.Parse(
        "{0} {1} objects are kept alive only by the events {2} and {3}, which together hold at least {4} through them.");

    private static readonly CompositeFormat ByMoreEvents = CompositeFormat.Parse(
        "{0} {1} objects are kept alive only by the events {2}, {3} and {4} more, which together hold at least {5} through them.");

    private static readonly CompositeFormat ByOneSubscription = CompositeFormat.Parse(
        "{0} {1} objects are kept alive only by their subscriptions to {2}, which holds at least {3} through them.");

    private static readonly CompositeFormat ByTwoSubscriptions = CompositeFormat.Parse(
        "{0} {1} objects are kept alive only by their subscriptions to {2} and {3}, which together hold at least {4} through them.");

    private static readonly CompositeFormat ByMoreSubscriptions = CompositeFormat.Parse(
        "{0} {1} objects are kept alive only by their subscriptions to {2}, {3} and {4} more, which together hold at least {5} through them.");

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        HeapDominators dominators = context.Dominators;
        ReferenceGraph graph = dominators.Graph;
        List<BusyEvent> events = BusyEvent.Of(heap, graph, heap.MulticastDelegates.Where(static d => d.Invocations >= MinLeakedSubscribers && !d.Root.IsPassing));
        HashSet<int> delegateLists = [.. heap.MulticastDelegates.Select(d => ClrDelegates.InvocationList(heap.GetObject(d.Address), d.Layout)).OfType<ulong>().Select(graph.NodeOf)];
        ILookup<bool, HandlerList> found = SubscriptionLists.Find(heap, dominators, delegateLists, MinLeakedSubscribers, cancellationToken).ToLookup(static l => l.Missing is null);
        List<HandlerList> lists = [.. found[true]];
        List<SubscriptionSource> sources = [.. events, .. lists];
        List<Finding> unread = [.. ChannelsLeftBehind.Find(context, MinLeakedSubscribers, cancellationToken).Concat(UnfreedHandles.Find(context, SignificantBytes(heap.LiveBytes), cancellationToken)).Take(MaxFindings)];
        if (sources.Count == 0 && !found[false].Any())
        {
            unread.AddRange(LessBusy().Take(MaxFindings - unread.Count));
            if (unread.Count > 0)
            {
                return new Detected(unread);
            }

            return new RuledOut($"No event, cancellation token or list of handlers has {Count(MinLeakedSubscribers)} or more subscribers.");
        }

        long threshold = SignificantBytes(heap.LiveBytes);
        var roles = new AsyncRoles(heap, graph);
        IReadOnlyList<EventLeak> held = HeldBy(sources);
        EventLeak[] leaks = [.. held.Where(l => l.Bytes >= threshold || l.Events.Any(e => IsCertain(sources[e.Event], graph.Types[l.Type]))).Take(MaxFindings)];
        (int Objects, string Text)? notChecked = NotChecked();
        if (leaks.Length == 0)
        {
            unread.AddRange(LessBusy().Take(MaxFindings - unread.Count));
        }

        if (leaks.Length + unread.Count > 0)
        {
            string[] notCheckedIds = notChecked is not { } other || leaks.Length == 0 ? [] :
                [context.AddEvidence(new CounterEvidence { Title = other.Text, Name = "subscribers-not-checked", Value = other.Objects, Unit = CounterUnit.Count })];
            return new Detected([.. leaks.Select(l => Report(context, heap, graph, sources, l, notCheckedIds)).Concat(unread).Take(MaxFindings)]);
        }

        if (notChecked is { Text: var unknown })
        {
            return new Inconclusive(OutcomeReason.ImageNotFound, unknown);
        }

        if (held is [var largest, ..])
        {
            string type = graph.Types[largest.Type].DisplayName ?? HeapGraph.UnknownType;
            SubscriptionSource source = sources[largest.Events[0].Event];
            string TooLittle(Func<long, string> size) =>
                $"{Count(largest.Subscribers.Count)} {type} objects are kept alive only by the delegates in {source.Name}, but that holds only {size(largest.Bytes)} through them, less than {size(threshold)} ({SignificantBytesReason(heap.LiveBytes, size: size)}), and may be no list of subscriptions.";
            return new RuledOut(TooLittle(Bytes)) { ExactReason = TooLittle(ExactBytes), Subjects = [Subject.Type(type), .. source.Fields(heap)] };
        }

        return new RuledOut(NoLeak(events.Count, lists.Count));

        IReadOnlyList<EventLeak> HeldBy(List<SubscriptionSource> all) => EventRetention.Find(
            graph.Graph, dominators.Index, graph.Size, graph.TypeNumber, roles.Of, EventSubscribers.Read(heap, dominators, all, MinLeakedSubscribers, cancellationToken), MinLeakedSubscribers,
            MaxFindings + all.Count - events.Count, cancellationToken);

        // Subscribers of events that have few each: many of them when an event of many objects is counted as one, or a few
        // that keep a large part of the heap alive.
        List<Finding> LessBusy()
        {
            var few = BusyEvent.Of(heap, graph, heap.MulticastDelegates.Where(static d => !d.Root.IsPassing)).Where(static e => e.Count >= MinLargeSubscribers).ToList();
            if (few.Count == 0)
            {
                return [];
            }

            return [.. EventRetention.Find(
                    graph.Graph, dominators.Index, graph.Size, graph.TypeNumber, new AsyncRoles(heap, graph).Of, EventSubscribers.Read(heap, dominators, few, MinLargeSubscribers, cancellationToken), MinLargeSubscribers,
                    MaxFindings, cancellationToken)
                .Where(l => l.Bytes >= SignificantBytes(heap.LiveBytes) || l.Subscribers.Count >= MinLeakedSubscribers)
                .Select(l => Report(context, heap, graph, [.. few], l, []))];
        }

        // The largest leak that would be one if a name that the dump lacks said that what holds it has subscriptions.
        (int Objects, string Text)? NotChecked()
        {
            List<SubscriptionSource> all = [.. sources, .. found[false]];
            return (found[false].Any() ? HeldBy(all) : held)
                .Where(l => !leaks.Any(r => r.Type == l.Type) && !ClrClosures.IsClosure(graph.Types[l.Type]))
                .SelectMany(static l => l.Events, (l, e) => (Leak: l, List: all[e.Event] as HandlerList))
                .FirstOrDefault(static l => l.List?.NamedBy is not null) is ({ } leak, { } list)
                ? (leak.Subscribers.Count, $"{Count(leak.Subscribers.Count)} {graph.Types[leak.Type].DisplayName} objects are kept alive only by the delegates in {list.Name}, but neither the dump nor this machine has the code of {list.NamedBy}, whose names would show whether that is a list of subscriptions.")
                : null;
        }
    }

    // Of a lambda that captured no object of the program, only the list tells what it is for: a weak event, for one, keeps
    // one for each of its listeners, and drops those whose listener is gone now and then.
    private static bool IsCertain(SubscriptionSource source, ClrType subscriber) =>
        source is not HandlerList list || (list.IsCertain && (list.Kind != SubscriptionKind.Handlers || !ClrClosures.IsClosure(subscriber)));

    private static string NoLeak(int events, int lists)
    {
        string busy = (events, lists) switch
        {
            (_, 0) => RuleSupport.Count(events, "event has", "events have"),
            (0, _) => RuleSupport.Count(lists, "cancellation token or list of handlers has", "cancellation tokens and lists of handlers have"),
            _ => $"{RuleSupport.Count(events, "event", "events")} and {RuleSupport.Count(lists, "cancellation token or list of handlers", "cancellation tokens and lists of handlers")} have",
        };
        return $"{busy} {Count(MinLeakedSubscribers)} or more subscribers, but {(lists == 0 ? "events" : "they")} alone keep no {Count(MinLeakedSubscribers)} subscribers of one type alive.";
    }

    private static Finding Report(RuleContext context, HeapGraph heap, ReferenceGraph graph, List<SubscriptionSource> sources, EventLeak leak, string[] notCheckedIds)
    {
        string typeName = TypeName(leak.Type);
        string shortName = ShortName(typeName);
        string count = Count(leak.Subscribers.Count);
        string[] names = [.. leak.Events.Select(e => sources[e.Event].Name)];
        bool onlyEvents = leak.Events.All(e => sources[e.Event].Kind == SubscriptionKind.Event);

        List<string> pathIds = [];
        foreach (EventShare share in leak.Events.Take(2))
        {
            if (sources[share.Event].PathTo(heap, graph, share.Example, shortName) is { } path)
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
                ? $"{HandlersOf(leak.Events[0], $"{count} {shortName} objects")} that nothing else keeps alive"
                : $"{count} {shortName} objects that only their handlers in {Count(names.Length)} {(onlyEvents ? "events" : "places")} keep alive",
            Name = "subscribers-referenced-only-by-event",
            Value = leak.Subscribers.Count,
            Unit = CounterUnit.Count,
            Objects = first.Objects(context.Runtime.Heap),
        });
        string[] shareIds = names.Length == 1 ? [] :
        [
            .. leak.Events.Take(MaxListed).Select(e => context.AddEvidence(new CounterEvidence
            {
                Title = HandlersOf(e, e.Subscribers == leak.Subscribers.Count ? "these objects" : $"{Count(e.Subscribers)} of these objects"),
                Name = "handlers-of-event",
                Value = sources[e.Event].Kind == SubscriptionKind.Recipients ? e.Subscribers : e.Handlers,
                Unit = CounterUnit.Count,
            })),
        ];
        string bytesId = context.AddEvidence(RetainedBytes(leak.Bytes, $"the {count} {shortName} subscribers of {names switch
        {
            [var only] => only,
            [var one, var two] => $"{one} and {two}",
            _ => $"{names[0]}, {names[1]} and {Count(names.Length - 2)} more{(onlyEvents ? " events" : "")}",
        }}"));
        string[] otherIds =
        [
            .. leak.Others.Take(MaxListed).Select(o => context.AddEvidence(new CounterEvidence
            {
                Title = $"{Count(o.Count)} {ShortName(TypeName(o.Type))} {(o.Count == 1 ? "subscriber" : "subscribers")} of {string.Join(", ", o.Events.Take(MaxListed).Select(e => sources[e.Event].Name))} also {(o.Count == 1 ? "keeps" : "keep")} some of that memory alive",
                Name = "other-subscribers",
                Value = o.Count,
                Unit = CounterUnit.Count,
            })),
        ];

        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(leak.Bytes, heap.LiveBytes),
            GivenStackGaps(Confidence.Medium, heap.UnscannedStacks),
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = typeName, EvidenceId = pathIds.FirstOrDefault() ?? countId },
                .. names.Take(2).Select((name, i) => new MessageArgument { Text = name, EvidenceId = pathIds.ElementAtOrDefault(i) ?? countId }),
                .. names.Length > 2 ? new[] { new MessageArgument { Text = Count(names.Length - 2), EvidenceId = countId } } : [],
                new MessageArgument { Text = Bytes(leak.Bytes), ExactText = ExactBytes(leak.Bytes), EvidenceId = bytesId },
            ],
            subjects: [Subject.Type(typeName), .. leak.Events.SelectMany(e => sources[e.Event].Fields(heap)).Distinct()],
            evidenceIds: [.. pathIds, countId, .. shareIds, bytesId, .. otherIds, .. notCheckedIds, .. StackGapEvidence(context, heap)],
            messageFormat: names.Length switch
            {
                1 => onlyEvents ? null : ByOneSubscription,
                2 => onlyEvents ? ByTwoEvents : ByTwoSubscriptions,
                _ => onlyEvents ? ByMoreEvents : ByMoreSubscriptions,
            },
            doubt: DoubtGivenStackGaps(
                "One dump cannot show whether the program keeps the subscribers alive on purpose, as a plug-in that only listens does.",
                heap.UnscannedStacks));

        string TypeName(int type) => graph.Types[type].DisplayName ?? HeapGraph.UnknownType;

        string HandlersOf(EventShare share, string subscribers)
        {
            SubscriptionSource source = sources[share.Event];
            string name = source.Objects == 1 ? source.Name : $"{source.Name}, on {Count(source.Objects)} objects,";
            string of = $"{Count(share.Handlers)} of the {Count(source.Count)}";
            return source.Kind switch
            {
                SubscriptionKind.Recipients => $"{Count(share.Subscribers)} of the {Count(source.Count)} recipients registered with {name} are {subscribers}",
                SubscriptionKind.Cancellation => $"{of} callbacks registered with the CancellationTokenSource {name} call {subscribers}",
                SubscriptionKind.Observers => $"{of} observers of {name} call {subscribers}",
                SubscriptionKind.Waits => $"{of} waits registered with the thread pool call {subscribers}",
                SubscriptionKind.Handlers => $"{of} handlers in {name} call {subscribers}",
                _ => $"{of} handlers of {name} call {subscribers}",
            };
        }
    }
}
