// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Tests.Graphs;

namespace DumpMiner.Tests.Analysis;

public sealed class EventRetentionTests
{
    private const int MinSubscribers = 3;

    private const int Tab = 1;
    private const int Pane = 2;
    private const int Other = 9;

    [Fact]
    public void Subscribers_of_two_events_are_one_leak()
    {
        var heap = new Heap();
        int changed = heap.Event();
        int resized = heap.Event();
        int[] tabs = heap.Nodes(4, Tab, 100);
        foreach (int tab in tabs)
        {
            heap.Subscribe(changed, tab);
            heap.Subscribe(resized, tab);
        }

        EventLeak leak = Assert.Single(heap.Find());

        Assert.Equal(Tab, leak.Type);
        Assert.Equal(tabs, leak.Subscribers);
        Assert.Equal([(changed, 4, 4), (resized, 4, 4)], leak.Events.Select(static e => (e.Event, e.Handlers, e.Subscribers)));
        Assert.Equal((4 * 100) + (8 * Heap.HandlerBytes), leak.Bytes);
        Assert.Equal(leak.Events[0].Example.Subscriber, leak.Events[1].Example.Subscriber);
        Assert.Empty(leak.Others);
    }

    [Fact]
    public void An_object_that_subscribed_twice_to_one_event_counts_once()
    {
        var heap = new Heap();
        int changed = heap.Event();
        int[] tabs = heap.Nodes(3, Tab, 100);
        foreach (int tab in tabs)
        {
            heap.Subscribe(changed, tab);
            heap.Subscribe(changed, tab);
        }

        EventLeak leak = Assert.Single(heap.Find());

        Assert.Equal(tabs, leak.Subscribers);
        Assert.Equal([(changed, 6, 3)], leak.Events.Select(static e => (e.Event, e.Handlers, e.Subscribers)));
        Assert.Equal((3 * 100) + (6 * Heap.HandlerBytes), leak.Bytes);
    }

    [Fact]
    public void What_a_subscriber_leads_to_does_not_keep_it_in_use()
    {
        var heap = new Heap();
        int changed = heap.Event();
        int[] tabs = heap.Nodes(3, Tab, 100);
        foreach (int tab in tabs)
        {
            // The handler is also in a field of the tab, and a child points back at it.
            heap.Edge(tab, heap.Subscribe(changed, tab));
            int child = heap.Node(Other, 10);
            heap.Edge(tab, child);
            heap.Edge(child, tab);
        }

        EventLeak leak = Assert.Single(heap.Find());

        Assert.Equal(tabs, leak.Subscribers);
        Assert.Equal(3 * (100 + 10 + Heap.HandlerBytes), leak.Bytes);
    }

    [Fact]
    public void Subscribers_that_something_in_use_references_are_not_leaked()
    {
        var heap = new Heap();
        int changed = heap.Event();
        int resized = heap.Event();
        int open = heap.Rooted(Other);
        int[] tabs = heap.Nodes(8, Tab, 100);
        int shared = heap.Node(Other, 1000);
        foreach (int tab in tabs)
        {
            heap.Subscribe(changed, tab);
            heap.Subscribe(resized, tab);
            heap.Edge(tab, shared);
        }

        int[] inUse = tabs[..5];
        foreach (int tab in inUse)
        {
            heap.Edge(open, tab);
        }

        EventLeak leak = Assert.Single(heap.Find());

        // What the open tabs lead to is in use as well, so the leak does not count it.
        Assert.Equal(tabs[5..], leak.Subscribers);
        Assert.Equal([(changed, 3, 3), (resized, 3, 3)], leak.Events.Select(static e => (e.Event, e.Handlers, e.Subscribers)));
        Assert.Equal((3 * 100) + (6 * Heap.HandlerBytes), leak.Bytes);

        heap.Edge(open, tabs[5]);
        Assert.Empty(heap.Find());
    }

    [Fact]
    public void Another_delegate_that_holds_the_handlers_keeps_the_subscribers_in_use()
    {
        // The event of an object that only a stack holds, or one with few handlers, is no event to the search.
        var heap = new Heap();
        int changed = heap.Event();
        int small = heap.Rooted(Other);
        foreach (int tab in heap.Nodes(4, Tab, 100))
        {
            heap.Subscribe(changed, tab);
            int handler = heap.Node(Heap.Handler, Heap.HandlerBytes);
            heap.Edge(small, handler);
            heap.Edge(handler, tab);
        }

        Assert.Empty(heap.Find());
    }

    [Fact]
    public void What_a_lone_listener_holds_is_in_use()
    {
        // One service lives only through the event and keeps every open tab, and the tabs listen too.
        var heap = new Heap();
        int changed = heap.Event();
        int service = heap.Node(Other, 50);
        heap.Subscribe(changed, service);
        foreach (int tab in heap.Nodes(4, Tab, 100))
        {
            heap.Subscribe(changed, tab);
            heap.Edge(service, tab);
        }

        Assert.Empty(heap.Find());
    }

    [Fact]
    public void Lone_listeners_that_hold_each_other_s_subscribers_are_all_in_use()
    {
        // The first service leads to the panes, and one pane to the tabs: neither type is leaked.
        var heap = new Heap();
        int changed = heap.Event();
        int service = heap.Node(Other, 50);
        heap.Subscribe(changed, service);
        int[] panes = heap.Nodes(MinSubscribers, Pane, 10);
        int[] tabs = heap.Nodes(4, Tab, 100);
        foreach (int subscriber in (int[])[.. panes, .. tabs])
        {
            heap.Subscribe(changed, subscriber);
        }

        heap.Edge(service, panes[0]);
        foreach (int tab in tabs)
        {
            heap.Edge(panes[1], tab);
        }

        Assert.Empty(heap.Find());
    }

    [Fact]
    public void A_subscriber_that_holds_what_an_async_call_waits_for_is_in_use()
    {
        // Tab -> completion source -> task -> list -> call. Only the source is in a field of the tab.
        var heap = new Heap();
        int changed = heap.Event();
        int resized = heap.Event();
        int[] tabs = heap.Nodes(4, Tab, 100);
        foreach (int tab in tabs)
        {
            heap.Subscribe(changed, tab);
            heap.Subscribe(resized, tab);
            int source = heap.Node(Heap.Signal, 24);
            int task = heap.Node(Heap.Signal, 72);
            int continuations = heap.Node(Heap.Link, 32);
            int call = heap.Node(Heap.Call, 120);
            heap.Edge(tab, source);
            heap.Edge(source, task);
            heap.Edge(task, continuations);
            heap.Edge(continuations, call);
            heap.Edge(call, tab);
        }

        Assert.Empty(heap.Find());

        // Without the waits, the same tabs are leaked.
        Assert.Equal(tabs, Assert.Single(heap.Find(waits: false)).Subscribers);
    }

    [Fact]
    public void A_subscriber_that_only_holds_or_leads_to_an_unfinished_call_can_be_leaked()
    {
        var heap = new Heap();
        int changed = heap.Event();
        int[] tabs = heap.Nodes(3, Tab, 100);
        int shared = heap.Node(Other, 8);
        int source = heap.Node(Heap.Signal, 24);
        int call = heap.Node(Heap.Call, 120);
        heap.Edge(shared, source);
        heap.Edge(source, call);
        foreach (int tab in tabs)
        {
            // The task of a call in a field, and an object of the program that has what some call waits for.
            heap.Subscribe(changed, tab);
            heap.Edge(tab, heap.Node(Heap.Call, 120));
            heap.Edge(tab, shared);
        }

        Assert.Equal(tabs, Assert.Single(heap.Find()).Subscribers);
    }

    [Fact]
    public void A_wait_that_something_in_use_can_end_does_not_keep_the_subscribers_in_use()
    {
        var heap = new Heap();
        int changed = heap.Event();
        int[] tabs = heap.Nodes(3, Tab, 100);
        int source = heap.Node(Heap.Signal, 24);
        heap.Edge(heap.Rooted(Other), source);
        heap.Edge(source, heap.Node(Heap.Call, 120));
        foreach (int tab in tabs)
        {
            heap.Subscribe(changed, tab);
            heap.Edge(tab, source);
        }

        Assert.Equal(tabs, Assert.Single(heap.Find()).Subscribers);
    }

    [Fact]
    public void Handlers_of_static_methods_keep_what_they_reference_in_use()
    {
        var heap = new Heap();
        int changed = heap.Event();
        int[] tabs = heap.Nodes(3, Tab, 100);
        foreach (int tab in tabs)
        {
            heap.Subscribe(changed, tab);
        }

        int unread = heap.Node(Heap.Handler, Heap.HandlerBytes);
        heap.Edge(heap.ListOf(changed), unread);
        Assert.Single(heap.Find());

        heap.Edge(unread, tabs[0]);
        Assert.Empty(heap.Find());
    }

    [Fact]
    public void Subscribers_that_lead_to_one_another_are_one_leak_of_the_fewest()
    {
        // Each tab leads to three panes that point back at it, and both listen, to different events.
        var heap = new Heap();
        int changed = heap.Event();
        int resized = heap.Event();
        int[] tabs = heap.Nodes(3, Tab, 100);
        foreach (int tab in tabs)
        {
            heap.Subscribe(changed, tab);
            foreach (int pane in heap.Nodes(3, Pane, 10))
            {
                heap.Subscribe(resized, pane);
                heap.Edge(tab, pane);
                heap.Edge(pane, tab);
            }
        }

        EventLeak leak = Assert.Single(heap.Find());

        // The handlers of the panes are not among what the tabs lead to.
        Assert.Equal((Tab, 3), (leak.Type, leak.Subscribers.Count));
        Assert.Equal((3 * (100 + Heap.HandlerBytes)) + (9 * 10), leak.Bytes);
        CoSubscribers panes = Assert.Single(leak.Others);
        Assert.Equal((Pane, 9), (panes.Type, panes.Count));
        Assert.Equal(resized, Assert.Single(panes.Events).Event);
    }

    [Fact]
    public void Leaks_of_events_that_share_no_subscriber_come_largest_first()
    {
        var heap = new Heap();
        int changed = heap.Event();
        int resized = heap.Event();
        int closed = heap.Event();
        int[] small = heap.Nodes(5, Tab, 10);
        int[] large = heap.Nodes(3, Tab, 100);
        int[] panes = heap.Nodes(3, Pane, 1000);
        Array.ForEach(small, t => heap.Subscribe(changed, t));
        Array.ForEach(large, t => heap.Subscribe(resized, t));
        Array.ForEach(panes, t => heap.Subscribe(closed, t));

        IReadOnlyList<EventLeak> leaks = heap.Find();

        Assert.Equal([panes, large, small], leaks.Select(static l => l.Subscribers));
        Assert.All(leaks, static l => Assert.Empty(l.Others));
        Assert.Equal([panes, large], heap.Find(maxLeaks: 2).Select(static l => l.Subscribers));
    }

    [Fact]
    public void Events_that_share_one_subscriber_are_one_leak()
    {
        var heap = new Heap();
        int first = heap.Event();
        int second = heap.Event();
        int third = heap.Event();
        int[] tabs = heap.Nodes(6, Tab, 100);
        Array.ForEach(tabs[..2], t => heap.Subscribe(first, t));
        Array.ForEach(tabs[1..4], t => heap.Subscribe(second, t));
        Array.ForEach(tabs[3..], t => heap.Subscribe(third, t));

        EventLeak leak = Assert.Single(heap.Find());

        Assert.Equal(tabs, leak.Subscribers);
        Assert.Equal([(second, 3), (third, 3), (first, 2)], leak.Events.Select(static e => (e.Event, e.Subscribers)));
    }

    [Fact]
    public void Memory_that_two_leaks_share_counts_once()
    {
        var heap = new Heap();
        int changed = heap.Event();
        int resized = heap.Event();
        int shared = heap.Node(Other, 5000);
        int[] tabs = heap.Nodes(3, Tab, 100);
        int[] panes = heap.Nodes(3, Pane, 10);
        Array.ForEach(tabs, t => heap.Subscribe(changed, t));
        Array.ForEach(panes, t => heap.Subscribe(resized, t));
        foreach (int subscriber in (int[])[.. tabs, .. panes])
        {
            heap.Edge(subscriber, shared);
        }

        IReadOnlyList<EventLeak> leaks = heap.Find();

        Assert.Equal([5000 + (3 * (100 + Heap.HandlerBytes)), 3 * (10 + Heap.HandlerBytes)], leaks.Select(static l => l.Bytes));
        Assert.Equal([(Pane, 3)], leaks[0].Others.Select(static o => (o.Type, o.Count)));
        Assert.Empty(leaks[1].Others);
    }

    [Fact]
    public void Random_heaps_give_what_a_search_by_the_definition_gives()
    {
        int leaking = 0;
        for (int seed = 0; seed < 400; seed++)
        {
            var random = new Random(seed);
            Heap heap = Heap.Random(random);

            IReadOnlyList<EventLeak> leaks = heap.Find();

            HashSet<int> kept = heap.KeptOnlyByEvents(MinSubscribers);
            Assert.All(leaks, l => Assert.All(l.Subscribers, s => Assert.Contains(s, kept)));
            Assert.All(leaks, l => Assert.True(l.Subscribers.Count >= MinSubscribers, $"seed {seed}"));

            // A subscriber in no leak belongs to events with too few of them, or to subscribers that a leak leads to.
            int[] unread = [.. kept.Except(leaks.SelectMany(static l => l.Subscribers))];
            HashSet<int> told = heap.LedToBy(leaks);
            Assert.All(heap.GroupsAmong(unread), g => Assert.True(g.Count(s => !told.Contains(s)) < MinSubscribers, $"seed {seed}: subscriber {g[0]} is in no leak"));

            Assert.Equal(told.Sum(heap.Size), leaks.Sum(static l => l.Bytes));
            Assert.Equal(leaks.OrderByDescending(static l => l.Bytes), leaks);
            leaking += leaks.Count > 1 ? 1 : 0;
        }

        // Many of the heaps must have something to find.
        Assert.InRange(leaking, 100, 400);
    }

    /// <summary>A heap to build by hand: node 0 references the roots, and each event has a list of handlers.</summary>
    private sealed class Heap
    {
        public const int Handler = 100;
        public const long HandlerBytes = 64;

        // The types of what an async call that waits is made of.
        public const int Signal = 101;
        public const int Link = 102;
        public const int Call = 103;

        private readonly List<(int Type, long Size)> _nodes = [(0, 0)];
        private readonly List<(int From, int To)> _edges = [];
        private readonly List<int> _lists = [];
        private readonly List<(int Event, int Handler, int Subscriber)> _handlers = [];

        public int Node(int type, long size)
        {
            _nodes.Add((type, size));
            return _nodes.Count - 1;
        }

        public int[] Nodes(int count, int type, long size) => [.. Enumerable.Range(0, count).Select(_ => Node(type, size))];

        public int Rooted(int type)
        {
            int node = Node(type, 8);
            Edge(0, node);
            return node;
        }

        public void Edge(int from, int to) => _edges.Add((from, to));

        /// <summary>A static event: its delegate, and the list that this has.</summary>
        public int Event()
        {
            int list = Node(Other, 800);
            Edge(Rooted(Handler), list);
            _lists.Add(list);
            return _lists.Count - 1;
        }

        public int ListOf(int @event) => _lists[@event];

        public int Subscribe(int @event, int subscriber)
        {
            int handler = Node(Handler, HandlerBytes);
            Edge(_lists[@event], handler);
            Edge(handler, subscriber);
            _handlers.Add((@event, handler, subscriber));
            return handler;
        }

        public long Size(int node) => _nodes[node].Size;

        private AsyncRole Role(int node) => _nodes[node].Type switch
        {
            Signal => AsyncRole.Signal,
            Link => AsyncRole.Link,
            Call => AsyncRole.Call,
            _ => AsyncRole.None,
        };

        public IReadOnlyList<EventLeak> Find(int maxLeaks = int.MaxValue, bool waits = true)
        {
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            var graph = CompressedGraph.FromEdges(_nodes.Count, [.. _edges]);
            var index = RetainedIndex.Compute(graph, Size, cancellationToken);
            return EventRetention.Find(
                graph,
                index,
                Size,
                node => _nodes[node].Type,
                node => waits ? Role(node) : AsyncRole.None,
                [.. _handlers.Select(h => new Subscription(h.Event, _lists[h.Event], h.Handler, h.Subscriber, [index.IsDeadEnd(h.Subscriber) ? h.Handler : h.Subscriber], [h.Subscriber]))],
                MinSubscribers,
                maxLeaks,
                cancellationToken);
        }

        /// <summary>A heap whose events have random subscribers, some in use and some with handlers that others reference.</summary>
        public static Heap Random(Random random)
        {
            var heap = new Heap();
            int count = random.Next(40, 200);
            CompressedGraph objects = HeapLikeGraph.Create(random, count);
            for (int node = 1; node < count; node++)
            {
                heap.Node(random.Next(10) == 0 ? random.Next(Signal, Call + 1) : random.Next(3), random.Next(1, 50));
            }

            // Leaving out some of the tree's edges leaves objects that only events can keep alive.
            foreach ((int from, int to) in Enumerable.Range(0, count).SelectMany(node => objects.Successors(node).ToArray().Select(target => (node, target))))
            {
                if (random.NextDouble() < 0.8)
                {
                    heap.Edge(from, to);
                }
            }

            int events = random.Next(1, 5);
            for (int number = 0; number < events; number++)
            {
                heap.Event();
                for (int subscribers = random.Next(MinSubscribers, 25); subscribers > 0; subscribers--)
                {
                    int handler = heap.Subscribe(number, random.Next(1, count));
                    if (random.NextDouble() < 0.1)
                    {
                        heap.Edge(random.Next(1, count), handler);
                    }
                }
            }

            return heap;
        }

        /// <summary>
        /// The subscribers that are garbage without the events, from the definition: search from the roots with the
        /// handlers of the subscribers in use, and start over whenever one more is.
        /// </summary>
        public HashSet<int> KeptOnlyByEvents(int minSubscribers)
        {
            HashSet<int> rooted = Reachable([0]);
            HashSet<int> calling = [.. _handlers.Where(h => LetsCallGoOn(h.Subscriber)).Select(static h => h.Handler)];
            while (true)
            {
                HashSet<int> alive = Reachable([0, .. calling]);
                HashSet<int> kept = [.. _handlers.Select(static h => h.Subscriber).Where(s => !alive.Contains(s))];
                HashSet<int> few = [.. kept.GroupBy(s => _nodes[s].Type).Where(g => g.Count() < minSubscribers).SelectMany(static g => g)];
                int before = calling.Count;
                calling.UnionWith(_handlers.Where(h => !kept.Contains(h.Subscriber) || few.Contains(h.Subscriber)).Select(static h => h.Handler));
                if (calling.Count == before)
                {
                    return kept;
                }
            }

            // By every way through signals and links that the roots do not lead to.
            bool LetsCallGoOn(int subscriber) => Targets(subscriber).Append(subscriber).Any(n => Role(n) == AsyncRole.Signal && (n == subscriber || !rooted.Contains(n)) && LeadsToCall(n, []));

            bool LeadsToCall(int node, HashSet<int> way) => way.Add(node) && Targets(node).Where(t => !rooted.Contains(t)).Any(
                t => Role(t) == AsyncRole.Call || (Role(t) != AsyncRole.None && LeadsToCall(t, way)));

            IEnumerable<int> Targets(int node) => _edges.Where(e => e.From == node && !_lists.Contains(node)).Select(static e => e.To);
        }

        /// <summary>The nodes that the leaks' handlers lead to and that nothing else does.</summary>
        public HashSet<int> LedToBy(IReadOnlyList<EventLeak> leaks)
        {
            HashSet<int> kept = KeptOnlyByEvents(MinSubscribers);
            HashSet<int> alive = Reachable([0, .. _handlers.Where(h => !kept.Contains(h.Subscriber)).Select(static h => h.Handler)]);
            HashSet<int> led = Reachable([.. _handlers.Where(h => leaks.Any(l => l.Subscribers.Contains(h.Subscriber))).Select(static h => h.Handler)]);
            led.ExceptWith(alive);
            return led;
        }

        /// <summary>The subscribers of each type that listen to events they share with one another.</summary>
        public IEnumerable<List<int>> GroupsAmong(int[] subscribers)
        {
            HashSet<int> left = [.. subscribers];
            while (left.Count > 0)
            {
                int type = _nodes[left.First()].Type;
                List<int> group = [left.First()];
                left.Remove(group[0]);
                for (int i = 0; i < group.Count; i++)
                {
                    HashSet<int> events = [.. _handlers.Where(h => h.Subscriber == group[i]).Select(static h => h.Event)];
                    int[] others = [.. _handlers.Where(h => events.Contains(h.Event) && _nodes[h.Subscriber].Type == type && left.Contains(h.Subscriber)).Select(static h => h.Subscriber).Distinct()];
                    group.AddRange(others);
                    left.ExceptWith(others);
                }

                yield return group;
            }
        }

        private HashSet<int> Reachable(IEnumerable<int> from)
        {
            ILookup<int, int> edges = _edges.Where(e => !_lists.Contains(e.From)).ToLookup(static e => e.From, static e => e.To);
            HashSet<int> seen = [.. from];
            var pending = new Queue<int>(seen);
            while (pending.TryDequeue(out int node))
            {
                foreach (int target in edges[node])
                {
                    if (seen.Add(target))
                    {
                        pending.Enqueue(target);
                    }
                }
            }

            return seen;
        }
    }
}
