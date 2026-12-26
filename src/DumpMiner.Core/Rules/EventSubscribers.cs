// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>
/// Reads which object each handler of some events, or of something else that has subscribers, stands for: the object whose method it calls. A handler that wraps
/// another delegate stands for that delegate's object, also when a library keeps that delegate in an object of its own. A lambda that captured variables runs on an object of its own,
/// which only the handler ever references, so that object says nothing of whether the subscriber is in use: the lambda
/// stands for the object whose method it is in, else for what else it captured.
/// </summary>
internal sealed class EventSubscribers
{
    // Delegates and closures nest this deep at most in practice; a deeper chain is damage.
    private const int MaxDepth = 8;

    // The fields of an object that only passes a call on: a delegate and what it is registered with.
    private const int MaxFieldsOfForwarder = 4;

    private const string LinkedCancellation = "System.Threading.CancellationTokenSource+Linked";

    private readonly HeapGraph _heap;
    private readonly ReferenceGraph _graph;
    private readonly RetainedIndex _index;
    private readonly int _shared;
    private readonly Dictionary<int, Closure> _closures = [];
    private readonly Dictionary<int, int> _captures = [];

    private EventSubscribers(HeapGraph heap, HeapDominators dominators, int shared)
    {
        _heap = heap;
        _graph = dominators.Graph;
        _index = dominators.Index;
        _shared = shared;
    }

    /// <summary>The subscriber of each handler that calls an object.</summary>
    /// <param name="heap">The live heap.</param>
    /// <param name="dominators">Its graph and dominators.</param>
    /// <param name="sources">The events and what else has subscribers; a subscription gives the position of its own here.</param>
    /// <param name="shared">
    /// An object that the lambdas of this many handlers captured is something they all use, such as the service that
    /// subscribed them or a logger, and says nothing of any one of them.
    /// </param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    public static List<Subscription> Read(HeapGraph heap, HeapDominators dominators, IReadOnlyList<SubscriptionSource> sources, int shared, CancellationToken cancellationToken) =>
        [
            .. Read(heap, dominators, sources.SelectMany((source, number) => source.Handlers(heap, dominators.Graph).Select(h => (number, h))), shared, cancellationToken)
                .Where(s => sources[s.Subscription.Event].Kind == SubscriptionKind.Event || CanSubscribe(dominators.Graph, s.Subscription.Subscriber))
                .Select(static s => s.Subscription),
        ];

    /// <summary>The subscriber of each handler that calls an object, with the handler.</summary>
    /// <param name="heap">The live heap.</param>
    /// <param name="dominators">Its graph and dominators.</param>
    /// <param name="handlers">The handlers, each with the number that <see cref="Subscription.Event"/> gives.</param>
    /// <param name="shared">As in the other overload.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    public static List<(Subscription Subscription, ListedHandler Handler)> Read(
        HeapGraph heap, HeapDominators dominators, IEnumerable<(int Source, ListedHandler Handler)> handlers, int shared, CancellationToken cancellationToken)
    {
        var subscribers = new EventSubscribers(heap, dominators, shared);
        List<(int Source, ListedHandler Handler, Called Called)> read = [];
        foreach ((int source, ListedHandler handler) in handlers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (subscribers.CalledBy(handler) is { } called)
            {
                read.Add((source, handler, called));
            }
        }

        // Which captured objects many lambdas share is known only once all are read.
        List<(Subscription Subscription, ListedHandler Handler)> subscriptions = [];
        foreach ((int source, ListedHandler handler, Called called) in read)
        {
            (int subscriber, int[] witnesses, int[] worksOn) = subscribers.StandsFor(called);
            subscriptions.Add((new Subscription(source, handler.List, handler.Item, subscriber, [.. witnesses, .. handler.EndedBy ?? []], worksOn), handler));
        }

        return subscriptions;
    }

    // Much of what .NET itself registers with a token or keeps in a list of handlers is part of a call that runs, or of
    // the list. A linked cancellation token source is not: it is registered with its parent's token until it is disposed.
    private static bool CanSubscribe(ReferenceGraph graph, int node) =>
        graph.Type(node)?.DisplayName is { } name && (ClrTasks.IsProgramMethod(name) || name.StartsWith(LinkedCancellation, StringComparison.Ordinal));

    // The object that subscribed, the nodes that tell whether it is in use, and the objects the handler works on.
    private (int Subscriber, int[] Witnesses, int[] WorksOn) StandsFor(Called called)
    {
        if (called.Closure is not { } closure)
        {
            return (called.Node, [called.Witness], [called.Node]);
        }

        Captured[] own = [.. closure.All.Where(c => _captures[c.Node] < _shared)];
        int[] worksOn = [.. own.Select(static c => c.Node)];

        // Any of them can be the object the lambda works on, so one in use is enough for the lambda to be.
        int program = Array.FindIndex(own, c => IsOfProgram(_graph.Type(c.Node)));
        if (called.IsForwarder && program < 0)
        {
            return (called.Node, [called.Witness], [called.Node]);
        }

        if (closure.This is { } self && own.Contains(self))
        {
            return (self.Node, [self.Witness], worksOn);
        }

        return (program >= 0 ? own[program].Node : called.Node, own.Length > 0 ? [.. own.Select(static c => c.Witness)] : [called.Witness], worksOn);
    }

    // The object a handler calls; null for a static method.
    private Called? CalledBy(ListedHandler handler)
    {
        Target? called = ClrDelegates.IsDelegate(handler.Called.Type!)
            ? Callee(handler.Called, handler.Witness)
            : _graph.NodeOf(handler.Called.Address) is >= 0 and var node ? new Target(handler.Called, node, handler.Witness) : null;
        if (called is not { } target)
        {
            return null;
        }

        bool forwards = IsForwarder(target);
        return new Called(target.Node, target.Witness, forwards || ClrClosures.IsClosure(target.Object.Type!) ? ClosureOf(target) : null, forwards);
    }

    // A library's small object around one delegate, as OptionsMonitor makes for each listener.
    private bool IsForwarder(Target target) =>
        !IsOfProgram(target.Object.Type) && !ClrClosures.IsClosure(target.Object.Type!) && target.Object.Type!.Fields.Length <= MaxFieldsOfForwarder &&
        _graph.Graph.Successors(target.Node).ToArray().Count(n => _graph.Type(n) is { } type && ClrDelegates.IsDelegate(type)) == 1;

    private static bool IsOfProgram(ClrType? type) => type?.DisplayName is { } name && ClrTasks.IsProgramMethod(name);

    // The object a delegate calls, through any delegates it wraps; null when the last one calls none.
    private Target? Callee(ClrObject @delegate, int witness)
    {
        for (int depth = 0; depth < MaxDepth; depth++)
        {
            if (ClrDelegates.Target(@delegate) is not { Type: { } type } target || _graph.NodeOf(target.Address) is not (>= 0 and var node))
            {
                return null;
            }

            witness = WitnessOf(node, witness);
            if (!ClrDelegates.IsDelegate(type))
            {
                return new Target(target, node, witness);
            }

            @delegate = target;
        }

        return null;
    }

    // What the lambda captured. Several handlers can run on one object, as those of two lambdas in one method do.
    private Closure ClosureOf(Target target)
    {
        if (!_closures.TryGetValue(target.Node, out Closure? closure))
        {
            closure = new Closure();
            Read(closure, target, [target.Node], depth: 0);
            foreach (Captured captured in closure.All)
            {
                CollectionsMarshal.GetValueRefOrAddDefault(_captures, captured.Node, out _)++;
            }

            _closures.Add(target.Node, closure);
        }

        return closure;
    }

    // Goes on through a lambda or a delegate it captured, such as the callback that a helper's lambda calls.
    private void Read(Closure closure, Target from, HashSet<int> seen, int depth)
    {
        if (from.Object.TryReadObjectField(ClrClosures.This, out ClrObject self) && self.IsValid && _graph.NodeOf(self.Address) is >= 0 and var selfNode && seen.Add(selfNode))
        {
            var captured = new Captured(selfNode, WitnessOf(selfNode, from.Witness));
            if (closure.This is null)
            {
                closure.This = captured;
            }
            else
            {
                closure.Others.Add(captured);
            }
        }

        foreach (int child in _graph.Graph.Successors(from.Node))
        {
            // A string or a boxed number does not live or die with a subscriber.
            if (_graph.Type(child) is not { IsString: false, IsValueType: false } type || !seen.Add(child))
            {
                continue;
            }

            Target? held = new Target(_heap.GetObject(_graph.Address(child)), child, WitnessOf(child, from.Witness));
            if (ClrDelegates.IsDelegate(type))
            {
                held = Callee(held.Value.Object, held.Value.Witness);
                if (held is null || !seen.Add(held.Value.Node))
                {
                    continue;
                }
            }

            if (!ClrClosures.HoldsVariables(held.Value.Object.Type!))
            {
                closure.Others.Add(new Captured(held.Value.Node, held.Value.Witness));
            }
            else if (depth < MaxDepth)
            {
                Read(closure, held.Value, seen, depth + 1);
            }
        }
    }

    // An object with a single referrer is in use when that referrer is.
    private int WitnessOf(int node, int referrer) => _index.IsDeadEnd(node) ? referrer : node;

    /// <param name="Object">An object that a delegate calls or a lambda captured.</param>
    /// <param name="Node">Its node.</param>
    /// <param name="Witness">The node that tells whether it is in use, as in <see cref="Subscription.Witnesses"/>.</param>
    private readonly record struct Target(ClrObject Object, int Node, int Witness);

    /// <param name="Node">The object a handler calls.</param>
    /// <param name="Witness">The node that tells whether it is in use.</param>
    /// <param name="Closure">What it captured, when it is the object of a lambda, or holds, when it passes the call on.</param>
    /// <param name="IsForwarder">Whether it is a library's object that passes the call on.</param>
    private readonly record struct Called(int Node, int Witness, Closure? Closure, bool IsForwarder);

    private readonly record struct Captured(int Node, int Witness);

    private sealed class Closure
    {
        /// <summary>The object whose method the lambda is in; null when the lambda does not use it.</summary>
        public Captured? This { get; set; }

        /// <summary>The other objects it captured.</summary>
        public List<Captured> Others { get; } = [];

        public IEnumerable<Captured> All => This is { } self ? Others.Prepend(self) : Others;
    }
}

/// <summary>An event with many subscribers: a field that holds a multicast delegate, on one object or more.</summary>
/// <param name="Name">The field, as <c>Namespace.Type.Field</c>; the delegate's type and root where the field is not known.</param>
/// <param name="Lists">The node of each list of handlers, and the delegate that uses it.</param>
internal sealed record BusyEvent(string Name, IReadOnlyDictionary<int, HeapDelegate> Lists) : SubscriptionSource(Name, SubscriptionKind.Event)
{
    public override long Count => Lists.Values.Sum(static d => d.Invocations);

    public override int Objects => Lists.Count;

    /// <summary>The events that <paramref name="delegates"/> hold, each once, however many objects have it, in name order.</summary>
    public static List<BusyEvent> Of(HeapGraph heap, ReferenceGraph graph, IEnumerable<HeapDelegate> delegates)
    {
        // Delegates of different lengths can share one list: the runtime adds to it in place. The longest is the event's.
        Dictionary<int, HeapDelegate> byList = [];
        foreach (HeapDelegate multicast in delegates)
        {
            if (ClrDelegates.InvocationList(heap.GetObject(multicast.Address), multicast.Layout) is { } list && graph.NodeOf(list) is >= 0 and var node
                && (!byList.TryGetValue(node, out HeapDelegate other) || other.Invocations < multicast.Invocations))
            {
                byList[node] = multicast;
            }
        }

        return [.. byList.GroupBy(l => NameOf(heap, l.Value), StringComparer.Ordinal).OrderBy(static g => g.Key, StringComparer.Ordinal).Select(static g => new BusyEvent(g.Key, g.ToDictionary()))];
    }

    public override IEnumerable<ListedHandler> Handlers(HeapGraph heap, ReferenceGraph graph)
    {
        foreach ((int list, HeapDelegate multicast) in Lists)
        {
            foreach (ClrObject handler in ClrDelegates.Invocations(heap.GetObject(multicast.Address), multicast.Layout))
            {
                if (graph.NodeOf(handler.Address) is >= 0 and var node)
                {
                    yield return new ListedHandler(list, node, handler, node);
                }
            }
        }
    }

    public override IEnumerable<Subject> Fields(HeapGraph heap) =>
        Lists.Values.SelectMany(d => FieldOf(heap, d) is { } field ? HeapFindings.FieldSubjects(field, d.Root) : [Subject.Type(TypeOf(heap, d)), .. HeapFindings.FieldSubjects(null, d.Root)]).Distinct();

    // The chain from the root to the event's delegate, then through the handler to the subscriber: the shortest chain from
    // the root could go through another event of the same object.
    public override ObjectPathEvidence? PathTo(HeapGraph heap, ReferenceGraph graph, Subscription example, string typeName)
    {
        HeapDelegate multicast = Lists[example.List];
        return heap.FindPath(multicast.Root.Object, multicast.Address) is { } toEvent && heap.FindPath(graph.Address(example.Handler), graph.Address(example.Subscriber)) is { } toSubscriber
            ? heap.DescribePath(multicast.Root, [.. toEvent, graph.Address(example.List), .. toSubscriber], $"How {Name} reaches a {typeName}")
            : null;
    }

    private static string NameOf(HeapGraph heap, HeapDelegate multicast) =>
        FieldOf(heap, multicast) ?? $"{TypeOf(heap, multicast)} in {multicast.Root.Place}";

    private static string TypeOf(HeapGraph heap, HeapDelegate multicast) => heap.GetObject(multicast.Address).Type?.DisplayName ?? HeapGraph.UnknownType;

    private static string? FieldOf(HeapGraph heap, HeapDelegate multicast) => HeapFindings.HolderField(heap, multicast.Root, multicast.Address, multicast.Referrer);
}
