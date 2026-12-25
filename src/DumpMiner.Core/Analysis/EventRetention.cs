// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;

namespace DumpMiner.Analysis;

/// <summary>
/// Finds the subscribers that only events keep alive. The graph is marked from node 0 without entering the events' lists
/// of handlers, so a subscriber that is not marked would be garbage if no event called it, whatever references it: a
/// second event, its own field that keeps the handler, or a child that points back at it. A subscriber that is marked is
/// in use, and so is one of a type with too few unmarked subscribers to look like a leak, such as a service that lives
/// only to listen: what their handlers lead to is marked as well, until nothing changes. A subscriber that holds what an
/// async call waits for is in use too: the call waits for the event.
/// </summary>
internal sealed class EventRetention
{
    private const int CancellationInterval = 1 << 16;

    // Another type's subscribers share a leak's memory when they lead to at least this share of it, in percent.
    private const int SharedPercent = 10;

    // A TaskCompletionSource has its task between it and the call that waits; a semaphore or a channel has a few objects more.
    private const int MaxLinks = 64;

    private readonly CompressedGraph _graph;
    private readonly RetainedIndex _index;
    private readonly Func<int, long> _size;
    private readonly Func<int, int> _type;
    private readonly Func<int, AsyncRole> _role;
    private readonly int _minSubscribers;
    private readonly CancellationToken _cancellationToken;
    private readonly ulong[] _lists;
    private readonly ulong[] _marked;
    private readonly List<int> _pending = [];
    private long _steps;

    private EventRetention(CompressedGraph graph, RetainedIndex index, Func<int, long> size, Func<int, int> type, Func<int, AsyncRole> role, int minSubscribers, CancellationToken cancellationToken)
    {
        _graph = graph;
        _index = index;
        _size = size;
        _type = type;
        _role = role;
        _minSubscribers = minSubscribers;
        _cancellationToken = cancellationToken;
        _lists = new ulong[Words];
        _marked = new ulong[Words];
    }

    private int Words => (_graph.NodeCount + 63) >> 6;

    /// <summary>The leaks among the subscribers of some events, the one that keeps the most memory alive first.</summary>
    /// <param name="graph">The live heap, whose node 0 references every root.</param>
    /// <param name="index">The dominators of <paramref name="graph"/>, for its dead ends.</param>
    /// <param name="size">The size of a node in bytes.</param>
    /// <param name="type">The number of a node's type.</param>
    /// <param name="role">What a node has to do with an async call that waits.</param>
    /// <param name="subscriptions">The handlers in the events' lists that call an object.</param>
    /// <param name="minSubscribers">The fewest subscribers of one type that make a leak.</param>
    /// <param name="maxLeaks">The most leaks returned.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static IReadOnlyList<EventLeak> Find(
        CompressedGraph graph,
        RetainedIndex index,
        Func<int, long> size,
        Func<int, int> type,
        Func<int, AsyncRole> role,
        IReadOnlyList<Subscription> subscriptions,
        int minSubscribers,
        int maxLeaks,
        CancellationToken cancellationToken)
    {
        var retention = new EventRetention(graph, index, size, type, role, minSubscribers, cancellationToken);
        List<Subscription> leaked = retention.KeptOnlyByEvents(subscriptions);
        return leaked.Count == 0 ? [] : retention.Leaks(retention.Grouped(leaked), maxLeaks);
    }

    // Marks what is alive without the events, and returns the subscriptions of the subscribers left unmarked.
    private List<Subscription> KeptOnlyByEvents(IReadOnlyList<Subscription> subscriptions)
    {
        ulong[] handlers = new ulong[Words];
        foreach (Subscription subscription in subscriptions)
        {
            Set(handlers, subscription.Handler);
            Set(_lists, subscription.List);
        }

        Mark(ReferenceGraph.VirtualRoot);

        // A handler of a static method calls no object, and a list can be longer than the event that uses it.
        foreach (int list in subscriptions.Select(static s => s.List).Distinct())
        {
            foreach (int target in _graph.Successors(list))
            {
                if (!Get(handlers, target))
                {
                    Mark(target);
                }
            }
        }

        // Every wait is looked for before any is marked, as two subscribers can hold what one call waits for.
        HashSet<int> resuming = [.. subscriptions.Where(s => s.WorksOn.Any(ResumesCall)).Select(static s => s.Handler)];
        List<Subscription> left = [.. subscriptions];
        MarkInUse(left, subscription => resuming.Contains(subscription.Handler));
        int before;
        do
        {
            before = left.Count;
            MarkInUse(left, subscription => subscription.Witnesses.Any(w => Get(_marked, w)));
            Dictionary<int, int> subscribers = CountByType(left);
            MarkInUse(left, subscription => subscribers[_type(subscription.Subscriber)] < _minSubscribers);
        }
        while (left.Count < before);

        return left;
    }

    // Whether an async call that has not finished waits for the object, or for something that the object has in a field. What
    // is alive without the events does not count: then something else can let the call go on.
    private bool ResumesCall(int node)
    {
        HashSet<int> seen = [];
        List<int> signals = _role(node) == AsyncRole.Signal ? [node] : [];
        if (signals.Count == 0)
        {
            foreach (int field in _graph.Successors(node))
            {
                if (!Get(_marked, field) && _role(field) == AsyncRole.Signal && seen.Add(field))
                {
                    signals.Add(field);
                }
            }
        }

        return signals.Any(LeadsToCall);

        bool LeadsToCall(int signal)
        {
            List<int> links = [signal];
            for (int next = 0; next < links.Count; next++)
            {
                foreach (int target in _graph.Successors(links[next]))
                {
                    if (Get(_marked, target) || !seen.Add(target))
                    {
                        continue;
                    }

                    switch (_role(target))
                    {
                        case AsyncRole.Call:
                            return true;
                        case not AsyncRole.None when links.Count < MaxLinks:
                            links.Add(target);
                            break;
                    }
                }
            }

            return false;
        }
    }

    // Takes the subscriptions in use out of the list and marks what their handlers lead to.
    private void MarkInUse(List<Subscription> subscriptions, Func<Subscription, bool> inUse) =>
        subscriptions.RemoveAll(subscription =>
        {
            if (!inUse(subscription))
            {
                return false;
            }

            Mark(subscription.Handler);
            return true;
        });

    // How many distinct subscribers there are of each type.
    private Dictionary<int, int> CountByType(List<Subscription> subscriptions)
    {
        Dictionary<int, int> counts = [];
        HashSet<int> seen = [];
        foreach (Subscription subscription in subscriptions)
        {
            if (seen.Add(subscription.Subscriber))
            {
                CollectionsMarshal.GetValueRefOrAddDefault(counts, _type(subscription.Subscriber), out _)++;
            }
        }

        return counts;
    }

    // Marks a node and everything it leads to without entering a list of handlers. A dead end has a single referrer, so
    // it is alive when that is, and is not marked itself unless it is the node asked for.
    private void Mark(int start)
    {
        if (Get(_marked, start))
        {
            return;
        }

        Set(_marked, start);
        _pending.Add(start);
        while (_pending.Count > 0)
        {
            ThrowIfCancellationDue();
            int node = _pending[^1];
            _pending.RemoveAt(_pending.Count - 1);
            if (Get(_lists, node))
            {
                continue;
            }

            foreach (int target in _graph.Successors(node))
            {
                if (!_index.IsDeadEnd(target) && !Get(_marked, target))
                {
                    Set(_marked, target);
                    _pending.Add(target);
                }
            }
        }
    }

    // One group for the subscribers of a type and the events that share some of them: an object leaks through all the
    // events it listens to, so events that share subscribers are one leak.
    private List<Group> Grouped(List<Subscription> subscriptions)
    {
        Dictionary<(int Type, int Event), (int Type, int Event)> parents = [];
        Dictionary<int, int> firstEvents = [];
        foreach (Subscription subscription in subscriptions)
        {
            int type = _type(subscription.Subscriber);
            parents.TryAdd((type, subscription.Event), (type, subscription.Event));
            if (!firstEvents.TryAdd(subscription.Subscriber, subscription.Event))
            {
                parents[Find((type, subscription.Event))] = Find((type, firstEvents[subscription.Subscriber]));
            }
        }

        Dictionary<(int Type, int Event), Group> groups = [];
        foreach (Subscription subscription in subscriptions)
        {
            (int Type, int Event) key = Find((_type(subscription.Subscriber), subscription.Event));
            ref Group? group = ref CollectionsMarshal.GetValueRefOrAddDefault(groups, key, out _);
            (group ??= new Group(key.Type)).Add(subscription);
        }

        return [.. groups.Values.Where(g => g.Subscribers.Count >= _minSubscribers)];

        (int Type, int Event) Find((int Type, int Event) of)
        {
            while (parents[of] is var parent && parent != of)
            {
                parents[of] = parents[parent];
                of = parent;
            }

            return of;
        }
    }

    // A leaked object often leads to others: a window to its controls, which point back at it. All of them are one leak,
    // told by the subscribers that lead to the most memory, or by the fewest when several lead to all of it. The memory
    // that two leaks share counts for the larger one.
    private List<EventLeak> Leaks(List<Group> groups, int maxLeaks)
    {
        var reached = new NodeSet(Words);
        var claimed = new NodeSet(Words);
        List<(Group Group, long Bytes)> measured = [];
        foreach (Group group in groups.OrderBy(static g => g.Subscribers.Count).ThenBy(static g => g.Subscribers.Min()))
        {
            // Subscribers that a group measured before leads to lead to no more than it does. They are a leak of their
            // own only when that group turns out to be none.
            long bytes = 0;
            if (IsLeft(group))
            {
                Reach(group, reached, node =>
                {
                    bytes += _size(node);
                    claimed.Add(node);
                });
            }

            measured.Add((group, bytes));
        }

        claimed.Clear();
        List<(Group Group, long Bytes, NodeSet Nodes)> leaks = [];
        Dictionary<(int Leak, Group Group), long> shared = [];
        foreach ((Group group, _) in measured.OrderByDescending(static m => m.Bytes))
        {
            if (leaks.Count == maxLeaks || !IsLeft(group))
            {
                continue;
            }

            long bytes = 0;
            var nodes = new NodeSet(Words);
            Reach(group, reached, node =>
            {
                if (!claimed.Contains(node))
                {
                    claimed.Add(node);
                    nodes.Add(node);
                    bytes += _size(node);
                    return;
                }

                int leak = leaks.FindIndex(l => l.Nodes.Contains(node));
                CollectionsMarshal.GetValueRefOrAddDefault(shared, (leak, group), out _) += _size(node);
            });
            leaks.Add((group, bytes, nodes));
        }

        return
        [
            .. leaks.Select((leak, number) => new EventLeak(
                leak.Group.Type,
                [.. leak.Group.Subscribers.Order()],
                leak.Group.EventShares(),
                leak.Bytes,
                [
                    .. groups.Where(g => g != leak.Group)
                        .Select(g => (Group: g, Count: Sharing(g, number, leak.Bytes, leak.Nodes)))
                        .Where(static o => o.Count > 0)
                        .OrderByDescending(static o => o.Count)
                        .ThenBy(static o => o.Group.Subscribers.Min())
                        .Select(static o => new CoSubscribers(o.Group.Type, o.Count, o.Group.EventShares())),
                ])).OrderByDescending(static l => l.Bytes),
        ];

        // Whether enough of a group's subscribers are in no leak yet.
        bool IsLeft(Group group) => group.Subscribers.Count(s => !claimed.Contains(s)) >= _minSubscribers;

        // How many subscribers of a group are among a leak's objects; all of them when they lead to much of its memory.
        int Sharing(Group group, int leak, long bytes, NodeSet nodes) =>
            shared.GetValueOrDefault((leak, group)) * 100 >= bytes * SharedPercent ? group.Subscribers.Count : group.Subscribers.Count(nodes.Contains);
    }

    // Visits every node that the group's handlers lead to and that is not marked, once each.
    private void Reach(Group group, NodeSet reached, Action<int> visit)
    {
        foreach (int handler in group.Handlers)
        {
            Enter(handler);
        }

        while (_pending.Count > 0)
        {
            ThrowIfCancellationDue();
            int node = _pending[^1];
            _pending.RemoveAt(_pending.Count - 1);
            foreach (int target in _graph.Successors(node))
            {
                if (!Get(_marked, target))
                {
                    Enter(target);
                }
            }
        }

        reached.Clear();

        void Enter(int node)
        {
            if (!reached.Contains(node))
            {
                reached.Add(node);
                _pending.Add(node);
                visit(node);
            }
        }
    }

    private void ThrowIfCancellationDue()
    {
        if ((++_steps & (CancellationInterval - 1)) == 0)
        {
            _cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static bool Get(ulong[] bits, int node) => (bits[node >> 6] & (1UL << (node & 63))) != 0;

    private static void Set(ulong[] bits, int node) => bits[node >> 6] |= 1UL << (node & 63);

    /// <summary>The subscribers of one type that some events keep alive, each event sharing some of them with another.</summary>
    private sealed class Group(int type)
    {
        private readonly Dictionary<int, Share> _events = [];

        public int Type { get; } = type;

        public HashSet<int> Subscribers { get; } = [];

        public HashSet<int> Handlers { get; } = [];

        public void Add(Subscription subscription)
        {
            Subscribers.Add(subscription.Subscriber);
            Handlers.Add(subscription.Handler);
            ref Share? share = ref CollectionsMarshal.GetValueRefOrAddDefault(_events, subscription.Event, out _);
            share ??= new Share();
            share.Handlers++;
            share.Subscribers.TryAdd(subscription.Subscriber, subscription);
        }

        public IReadOnlyList<EventShare> EventShares()
        {
            // The same subscriber stands for the others in as many events as can be.
            int example = Subscribers.MaxBy(s => (_events.Values.Count(e => e.Subscribers.ContainsKey(s)), -s));
            return
            [
                .. _events.OrderByDescending(static e => e.Value.Subscribers.Count).ThenByDescending(static e => e.Value.Handlers).ThenBy(static e => e.Key)
                    .Select(e => new EventShare(e.Key, e.Value.Handlers, e.Value.Subscribers.Count, e.Value.Subscribers.TryGetValue(example, out Subscription shared) ? shared : e.Value.Subscribers[e.Value.Subscribers.Keys.Min()])),
            ];
        }

        private sealed class Share
        {
            public int Handlers { get; set; }

            public Dictionary<int, Subscription> Subscribers { get; } = [];
        }
    }
}

/// <summary>One handler in an event's list, and the object it stands for.</summary>
/// <param name="Event">The number of the event.</param>
/// <param name="List">The node of the array that holds the event's handlers. An event of many objects has a list on each.</param>
/// <param name="Handler">The node of the handler's delegate.</param>
/// <param name="Subscriber">The node of the object that subscribed.</param>
/// <param name="Witnesses">
/// The nodes that tell whether the subscriber is in use: it is when any of them is alive without the events. Usually the
/// subscriber itself; for an object with a single referrer, the first object with several on the way back to the handler,
/// or the handler.
/// </param>
/// <param name="WorksOn">The nodes of the objects the handler works on: the subscriber, or what a lambda captured.</param>
internal readonly record struct Subscription(int Event, int List, int Handler, int Subscriber, IReadOnlyList<int> Witnesses, IReadOnlyList<int> WorksOn);

/// <summary>Subscribers of one type that only events keep alive.</summary>
/// <param name="Type">The number of their type.</param>
/// <param name="Subscribers">Their nodes, in address order.</param>
/// <param name="Events">The events they listen to, the one most of them listen to first.</param>
/// <param name="Bytes">What they, their handlers and what these lead to take, without what is alive some other way and what a larger leak counts.</param>
/// <param name="Others">Subscribers that keep some of that memory alive too: of other types, or of events that share none of these subscribers.</param>
internal sealed record EventLeak(int Type, IReadOnlyList<int> Subscribers, IReadOnlyList<EventShare> Events, long Bytes, IReadOnlyList<CoSubscribers> Others);

/// <summary>What one event has of a leak.</summary>
/// <param name="Event">The number of the event.</param>
/// <param name="Handlers">How many of the event's handlers call the leak's subscribers.</param>
/// <param name="Subscribers">How many of the leak's subscribers these handlers call.</param>
/// <param name="Example">One of these handlers; those of a leak's events call the same subscriber where one listens to them all.</param>
internal readonly record struct EventShare(int Event, int Handlers, int Subscribers, Subscription Example);

/// <summary>Other subscribers that keep some of a leak's memory alive.</summary>
/// <param name="Type">The number of their type.</param>
/// <param name="Count">How many they are.</param>
/// <param name="Events">The events they listen to.</param>
internal sealed record CoSubscribers(int Type, int Count, IReadOnlyList<EventShare> Events);
