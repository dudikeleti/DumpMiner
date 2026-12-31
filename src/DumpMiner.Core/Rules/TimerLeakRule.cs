// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0105: objects that only their own periodic timers keep alive: the shape of a missing Dispose.</summary>
internal sealed class TimerLeakRule : IRule
{
    // A few objects that live as long as their own timers can be by design; this many of one type are not.
    private const int MinObjects = 100;

    // At most this many other methods, or types of other objects, get a line of evidence each.
    private const int MaxListed = 5;

    // What a timer of a library often works on, so that it does not keep the object that the reference leads to.
    private const string WeakReference = "System.WeakReference";

    private const string Incomplete = "Some lists of timers could not be read to their end, so there can be more.";

    private static readonly CompositeFormat ByLoop = CompositeFormat.Parse(
        "{0} objects that nothing in use references stay alive only because {1} awaits a periodic timer in a loop on each of them.");

    private static readonly CompositeFormat ByDelayLoop = CompositeFormat.Parse(
        "{0} objects that nothing in use references stay alive only because {1} awaits a delay in a loop on each of them.");

    private static readonly CompositeFormat ByStartingAgain = CompositeFormat.Parse(
        "{0} objects that nothing in use references stay alive only because timers that call {1}, which starts them again, hold them.");

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0105",
        Title = "Timer leak",
        Problem = "timer-leak",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        FindsWhatIsMissing = true,
        Libraries = ["System.Reactive.dll"],
        Description =
            "Reports at least 100 objects of one type that would be garbage if timers did not call them again and again: objects "
            + "that started a timer and were dropped without stopping it. The runtime's timer queue references every timer "
            + "that runs, the timer its callback and state, and the callback the object, so the object and everything it "
            + "references stay in memory, and the callback keeps running, until the process ends. It looks at "
            + "System.Threading.Timer, System.Timers.Timer, the timers of TimeProvider and of Rx, those that fire once but whose "
            + "method starts them again, loops of async methods that await a PeriodicTimer or a delay and that nothing awaits, "
            + "and the timers of a WPF, Avalonia or Windows Forms user interface. It also reports at least 100 "
            + "CancellationTokenSource objects that were dropped without Dispose before their time-out went off, when they keep "
            + "at least 16 MiB and 10% of the live heap alive until then, and at least 20 objects of one type that only their own "
            + "threads still work on while the program keeps others of that type, 100 that only timers which fire once and are set for a "
            + "minute or longer still keep while the program keeps a few others, and at least 50 web requests without a client that a loop with a "
            + "delay still serves. An object that anything in "
            + "use references does not count, nor does one whose timer something in use can still stop, or that an async call "
            + "waits for. A lambda stands for the object it runs for. At most 5 findings, largest first.",
        MessageFormat = CompositeFormat.Parse("{0} objects that nothing in use references stay alive only because periodic timers that call {1} hold them."),
        OtherMessageFormats = [ByStartingAgain, ByLoop, ByDelayLoop, DroppedTimeOuts.Message, DroppedTimeOuts.MessageWithCallback, OutlivedTimers.Message, AbandonedRequests.Message, DroppedWorkers.Message],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        // An object referenced from memory the dump lacks would look dropped.
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        TimerQueues queues = ClrTimers.Read(context.Runtime, cancellationToken)
            ?? throw new InvalidOperationException("The runtime's timer queue has fields this version does not read.");
        HeapGraph heap = context.Heap;
        HeapDominators dominators = context.Dominators;
        ReferenceGraph graph = dominators.Graph;
        var roles = new AsyncRoles(heap, graph);
        TimedCallsFound found = TimedCalls.Find(context, queues, roles, cancellationToken);
        LeaksByMethod leaks = Leaks(found.Repeated);
        string[] gapIds = [.. NotChecked(context, Leaks(found.Undecided).Found.Sum(static l => l.Subscribers.Count), found, out string? notChecked), .. StackGapEvidence(context, heap)];
        Finding[] timeOuts = [.. DroppedTimeOuts.Find(context, queues, roles, MinObjects, gapIds, cancellationToken)];
        Finding[] others =
        [
            .. new[]
            {
                DroppedWorkers.Find(context, roles, gapIds, cancellationToken),

                // A time-out that is reported for the memory it keeps would be found again by what it works on.
                timeOuts.Length == 0 ? OutlivedTimers.Find(context, queues, roles, MinObjects, gapIds, cancellationToken) : null,
            }.OfType<Finding>().Concat(AbandonedRequests.Find(context, found.Abandoned, gapIds)).Concat(timeOuts).Take(MaxFindings - leaks.Found.Count),
        ];
        if (leaks.Found.Count + others.Length == 0)
        {
            if (notChecked is not null)
            {
                return new Inconclusive(OutcomeReason.ImageNotFound, queues.Complete ? notChecked : $"{notChecked} {Incomplete}") { EvidenceIds = gapIds };
            }

            string message = (queues.Count, found.Timers) switch
            {
                (0, 0) => "No timer is running.",
                (var running, 0) => $"{Count(running)} {(running == 1 ? "timer is" : "timers are")} running, and none is a periodic timer that the program holds.",
                _ => $"No periodic timers alone keep {Count(MinObjects)} objects of one type alive that nothing in use references and whose timers nothing in use can stop; {Count(found.Timers)} periodic {(found.Timers == 1 ? "timer" : "timers")} checked.",
            };
            return queues.Complete ? new RuledOut(message) { EvidenceIds = gapIds } : new Inconclusive(OutcomeReason.DumpDamaged, $"{message} {Incomplete}") { EvidenceIds = gapIds };
        }

        ILookup<(int, int), ulong> queueOf = found.Repeated.Calls.ToLookup(static c => (c.Handler.List, c.Handler.Item), static c => c.Queue);
        using var holders = new HeapHolders(heap, dominators, cancellationToken);
        return new Detected([.. leaks.Found.Select(l => Report(context, heap, graph, holders, l, leaks.Methods, leaks.Kinds, queueOf, queues.Complete, gapIds)), .. others]);

        // The methods called take the place of the events: an object that several timers call is one leak.
        LeaksByMethod Leaks(TimedCallList timed)
        {
            List<string> methods = [];
            List<TimedCallKind> kinds = [];
            Dictionary<string, int> numbers = new(StringComparer.Ordinal);
            List<Subscription> subscriptions = [];
            foreach ((Subscription subscription, _) in EventSubscribers.Read(heap, dominators, timed.Calls.Select(static (c, i) => (i, c.Handler)), MinObjects, cancellationToken))
            {
                TimedCall call = timed.Calls[subscription.Event];
                if (graph.Type(subscription.Subscriber) is not { DisplayName: { } name } type || name.StartsWith(WeakReference, StringComparison.Ordinal) || ClrClosures.IsClosure(type) ||
                    call.MethodOn(graph.Address(subscription.Subscriber)) is not { } method)
                {
                    continue;
                }

                if (!numbers.TryGetValue(method, out int number))
                {
                    numbers.Add(method, number = methods.Count);
                    methods.Add(method);
                    kinds.Add(call.Kind);
                }

                subscriptions.Add(subscription with { Event = number });
            }

            return new LeaksByMethod(
                subscriptions.Count < MinObjects ? [] : EventRetention.Find(graph.Graph, dominators.Index, graph.Size, graph.TypeNumber, Role, subscriptions, MinObjects, MaxFindings, cancellationToken),
                methods,
                kinds);

            // An object leads to its own loop, which is not a call that it has to resume.
            AsyncRole Role(int node) => timed.Loops.Contains(node) ? AsyncRole.None : roles.Of(node);
        }
    }

    /// <summary>
    /// The objects that only timers which fire once keep alive, and the requests without a client that wait for one, when
    /// neither the dump nor this machine has the code that would show whether they do it again: as a sentence for a
    /// message, null when there are none, and as evidence.
    /// </summary>
    private static string[] NotChecked(RuleContext context, int objects, TimedCallsFound found, out string? sentence)
    {
        int requests = found.AbandonedNotChecked >= AbandonedRequests.MinRequests ? found.AbandonedNotChecked : 0;
        string why = $"neither the dump nor this machine has the code of {RuleSupport.List([.. found.Missing])}, which would show whether that goes on and on";
        (string Name, int Value, string Held)[] waiting =
        [
            ("timers-not-checked", objects, $"{Count(objects)} objects that nothing in use references stay alive only because timers that fire once will call them or resume their methods"),
            ("requests-not-checked", requests, $"{Count(requests)} web requests whose clients have gone wait for a timer that fires once"),
        ];
        waiting = [.. waiting.Where(static w => w.Value > 0)];
        sentence = waiting.Length == 0 ? null : string.Join(" ", waiting.Select(w => $"{w.Held}, but {why}."));
        return
        [
            .. waiting.Select(w => context.AddEvidence(new CounterEvidence
            {
                Title = $"{w.Held}, and are not reported: {why}",
                Name = w.Name,
                Value = w.Value,
                Unit = CounterUnit.Count,
            })),
        ];
    }

    /// <param name="Found">The leaks, whose events are numbers of methods.</param>
    /// <param name="Methods">The methods that the timers call.</param>
    /// <param name="Kinds">What makes the calls of each method come again.</param>
    private sealed record LeaksByMethod(IReadOnlyList<EventLeak> Found, List<string> Methods, List<TimedCallKind> Kinds);

    private static Finding Report(
        RuleContext context, HeapGraph heap, ReferenceGraph graph, HeapHolders holders, EventLeak leak, List<string> methods, List<TimedCallKind> kinds,
        ILookup<(int, int), ulong> queueOf, bool complete, string[] gapIds)
    {
        string method = methods[leak.Events[0].Event];
        (Confidence confidence, CompositeFormat? format, string? doubt) = kinds[leak.Events[0].Event] switch
        {
            TimedCallKind.StartedAgain => (Confidence.Medium, ByStartingAgain, "The code of the method starts the timer again, but one dump cannot show whether it does each time."),
            TimedCallKind.Loop => (Confidence.Medium, ByLoop, "One dump cannot show whether the loops are meant to run as long as the program does, or end when something tells them to."),
            TimedCallKind.DelayLoop => (Confidence.Low, ByDelayLoop, "One dump cannot show whether the loops go on for good, or end by themselves, as those that try something again a few times do."),
            _ => (Confidence.High, (CompositeFormat?)null, (string?)null),
        };
        string typeName = TypeName(leak.Type);
        string count = Count(leak.Subscribers.Count);
        var first = new FirstAddresses();
        foreach (int owner in leak.Subscribers)
        {
            first.Add(graph.Address(owner));
        }

        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{count} {ShortName(typeName)} objects that only timers keep alive{(complete ? "" : $"; {Incomplete}")}",
            Name = "objects-kept-alive-by-timers",
            Value = leak.Subscribers.Count,
            Unit = CounterUnit.Count,
            Objects = first.Objects(context.Runtime.Heap),
        });
        string bytesId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Bytes(leak.Bytes)} kept alive by those objects and what only they reference",
            ExactTitle = $"{ExactBytes(leak.Bytes)} kept alive by those objects and what only they reference",
            Name = "bytes-kept-alive-by-timers",
            Value = leak.Bytes,
            Unit = CounterUnit.Bytes,
        });
        string[] methodIds = leak.Events.Count == 1 ? [] :
        [
            .. leak.Events.Take(MaxListed).Select(e => context.AddEvidence(new CounterEvidence
            {
                Title = $"{Count(e.Handlers)} timers that call {methods[e.Event]} on {(e.Subscribers == leak.Subscribers.Count ? "these objects" : $"{Count(e.Subscribers)} of these objects")}",
                Name = "timers-of-method",
                Value = e.Handlers,
                Unit = CounterUnit.Count,
            })),
        ];
        string[] otherIds =
        [
            .. leak.Others.Take(MaxListed).Select(o => context.AddEvidence(new CounterEvidence
            {
                Title = $"{Count(o.Count)} {ShortName(TypeName(o.Type))} {(o.Count == 1 ? "object" : "objects")} that timers call through {string.Join(", ", o.Events.Take(MaxListed).Select(e => methods[e.Event]))} also {(o.Count == 1 ? "keeps" : "keep")} some of that memory alive",
                Name = "other-timed-objects",
                Value = o.Count,
                Unit = CounterUnit.Count,
            })),
        ];
        string[] pathIds = PathTo(heap, graph, holders, leak.Events[0].Example, queueOf, ShortName(typeName)) is { } path ? [context.AddEvidence(path)] : [];

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            GivenStackGaps(confidence, heap.UnscannedStacks),
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = method, EvidenceId = countId },
            ],
            subjects: [Subject.Method(method), Subject.Type(typeName)],
            evidenceIds: [countId, bytesId, .. methodIds, .. otherIds, .. pathIds, .. gapIds],
            messageFormat: format,
            doubt: DoubtGivenStackGaps(doubt, heap.UnscannedStacks));

        string TypeName(int type) => graph.Types[type].DisplayName ?? HeapGraph.UnknownType;
    }

    // The timers between the first of a queue and the example say nothing, and can be thousands.
    private static ObjectPathEvidence? PathTo(HeapGraph heap, ReferenceGraph graph, HeapHolders holders, Subscription example, ILookup<(int, int), ulong> queueOf, string typeName) =>
        queueOf[(example.List, example.Handler)].FirstOrDefault() is > 0 and var queue && holders.ChainTo(queue) is { } chain &&
        heap.FindPath(graph.Address(example.Handler), graph.Address(example.Subscriber)) is { } toOwner
            ? heap.DescribePath(chain.Root, [.. chain.Path.Append(graph.Address(example.List)).Where(static a => a != 0).Concat(toOwner).Distinct()], $"How the timers reach a {typeName}")
            : null;
}
