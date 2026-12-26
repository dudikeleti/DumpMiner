// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>
/// Finds what keeps many subscriptions without being an event: the callbacks registered with a cancellation token, the
/// observers of an Rx subject, the recipients of a messenger, and collections of handlers, such as those of an event
/// aggregator or of the events that .NET keeps in a dictionary. A queue of work is none of these: each of its delegates
/// runs once.
/// </summary>
internal sealed class SubscriptionLists
{
    private const string CallbackNode = ClrHosts.CallbackType;
    private const string CancellationToken = "System.Threading.CancellationToken";
    private const string RegisteredWait = "System.Threading.RegisteredWaitHandle";
    private const string RegisteredWaits = "the thread pool's list of registered waits";

    // The key of the maps that the MVVM Toolkit's messenger keeps its recipients in. Without the names in the library's file,
    // the maps are its arrays of structs: it has no others with many items.
    private const string Recipient = ".Mvvm.Messaging.StrongReferenceMessenger+Recipient";
    private static readonly string[] MessengerFiles = ["CommunityToolkit.Mvvm.dll", "Microsoft.Toolkit.Mvvm.dll"];

    // The objects between a list and a delegate it leads to, such as the operators of an Rx query, and the entries of a
    // list looked at to tell whether it holds handlers.
    private const int MaxLinks = 64;
    private const int Sample = 64;

    // The objects between a list and the field to name it by, such as a list, a dictionary and a subject.
    private const int MaxOwners = 10;

    private static readonly string[] QueuePrefixes =
    [
        "System.Collections.Generic.Queue<",
        "System.Collections.Generic.Stack<",
        "System.Collections.Generic.PriorityQueue<",
        "System.Collections.Generic.Deque<",
        "System.Collections.Concurrent.ConcurrentQueueSegment<",
        "System.Collections.Concurrent.ConcurrentBag<",
        "System.Threading.ThreadPoolWorkQueue",
    ];

    // What the types that stand between a list and a handler are called, and the fields that have such lists.
    private static readonly string[] SubscriptionWords = ["Subscri", "Handler", "Observer", "Listener", "Callback", "Registration", "Subject", "EventInvoke", "System.Reactive."];

    // Types that only pass on what they are part of: the field to name is above them.
    private static readonly string[] PartPrefixes = ["System.Collections.", "System.Reactive.", "System.Threading.CancellationTokenSource", "CommunityToolkit.Mvvm.Messaging.", "Microsoft.Toolkit.Mvvm.Messaging.", .. MessengerFiles.Select(static f => f + "!")];

    private readonly HeapGraph _heap;
    private readonly HeapDominators _dominators;
    private readonly ReferenceGraph _graph;
    private readonly int _minHandlers;
    private readonly CancellationToken _cancellationToken;
    private readonly TypeKind[] _kinds;

    private SubscriptionLists(HeapGraph heap, HeapDominators dominators, int minHandlers, CancellationToken cancellationToken)
    {
        _heap = heap;
        _dominators = dominators;
        _graph = dominators.Graph;
        _minHandlers = minHandlers;
        _cancellationToken = cancellationToken;
        _kinds = [.. _graph.Types.Select(KindOf)];
    }

    private enum TypeKind : byte
    {
        Other,
        Array,
        Delegate,

        /// <summary>A delegate that returns a value, such as a factory: whoever calls it wants the value.</summary>
        Factory,

        /// <summary>An object of a collection that hands each of its items out once.</summary>
        Queue,

        /// <summary>A callback registered with a cancellation token source: an item of a linked list.</summary>
        Callback,

        /// <summary>The waits that one of the thread pool's wait threads watches.</summary>
        Waits,

        /// <summary>An object of a library whose name does not tell that it stands between a list and a delegate.</summary>
        Library,

        /// <summary>An object that can stand between a list and a delegate.</summary>
        Link,

        /// <summary>An object that may be one, since neither the dump nor this machine has the file that names its type.</summary>
        Unnamed,
    }

    /// <summary>The lists with at least <paramref name="minHandlers"/> handlers, in name order.</summary>
    /// <param name="heap">The live heap.</param>
    /// <param name="dominators">Its graph and dominators.</param>
    /// <param name="events">The lists that multicast delegates use, which are not looked at again.</param>
    /// <param name="minHandlers">The fewest handlers of a list.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static List<HandlerList> Find(HeapGraph heap, HeapDominators dominators, IReadOnlySet<int> events, int minHandlers, CancellationToken cancellationToken) =>
        new SubscriptionLists(heap, dominators, minHandlers, cancellationToken).Find(events);

    private List<HandlerList> Find(IReadOnlySet<int> events)
    {
        List<int> arrays = [];
        List<int> waits = [];
        HashSet<int> queued = [];
        Dictionary<ulong, List<int>> callbacks = [];
        for (int node = _graph.FirstObject; node < _graph.NodeCount; node++)
        {
            if ((node & 0xFFFF) == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            switch (Kind(node))
            {
                case TypeKind.Array when _graph.Graph.Successors(node).Length >= _minHandlers && !events.Contains(node):
                    arrays.Add(node);
                    break;
                case TypeKind.Waits:
                    waits.Add(node);
                    break;
                case TypeKind.Queue:
                    foreach (int part in _graph.Graph.Successors(node))
                    {
                        queued.Add(part);
                    }

                    break;
                case TypeKind.Callback when _heap.GetObject(_graph.Address(node)).TryReadObjectField("Registrations", out ClrObject registrations) && registrations.IsValid:
                    (CollectionsMarshal.GetValueRefOrAddDefault(callbacks, registrations.Address, out _) ??= []).Add(node);
                    break;
            }
        }

        List<Found> found = [];
        foreach ((ulong registrations, List<int> nodes) in callbacks)
        {
            if (nodes.Count >= _minHandlers && Callbacks(registrations, nodes) is { } list)
            {
                found.Add(list);
            }
        }

        if (Waits(waits) is { } registeredWaits)
        {
            found.Add(registeredWaits);
        }

        foreach (int array in arrays)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!queued.Contains(array) && Handlers(array) is { } list)
            {
                found.Add(list);
            }
        }

        return found.Count == 0 ? [] : Named(found);
    }

    // The callbacks of one cancellation token source. The object that a callback runs for is the state it was registered
    // with, or what its delegate calls: Register(Action) passes the delegate as the state of a callback of .NET's own.
    private Found? Callbacks(ulong registrations, List<int> nodes)
    {
        List<ListedHandler> handlers = [];
        int registered = 0;
        foreach (int node in nodes)
        {
            ClrObject callback = _heap.GetObject(_graph.Address(node));
            int before = handlers.Count;
            foreach (string field in (ReadOnlySpan<string>)["CallbackState", "Callback"])
            {
                if (callback.TryReadObjectField(field, out ClrObject called) && called is { IsValid: true, Type.IsString: false } && _graph.NodeOf(called.Address) is >= 0 and var calledNode)
                {
                    handlers.Add(new ListedHandler(node, calledNode, called, calledNode));
                }
            }

            registered += handlers.Count > before ? 1 : 0;
        }

        return registered >= _minHandlers
            ? new Found(
                _heap.GetObject(registrations).TryReadObjectField("Source", out ClrObject source) && source.IsValid ? source.Address : registrations,
                registrations, nodes, handlers, registered, SubscriptionKind.Cancellation, [.. nodes.Select(_graph.Address)], IsLoose: false)
            : null;
    }

    // What the thread pool calls when wait handles are signaled. Each of its wait threads watches at most 63 of them. Code
    // that still has the handle of a wait can end it.
    private Found? Waits(List<int> arrays)
    {
        List<ListedHandler> handlers = [];
        foreach (int array in arrays)
        {
            foreach (int wait in _graph.Graph.Successors(array))
            {
                if (_heap.GetObject(_graph.Address(wait)).TryReadObjectField("_callbackHelper", out ClrObject helper) && helper.IsValid &&
                    helper.TryReadObjectField("_waitOrTimerCallback", out ClrObject callback) && callback.IsValid && ClrDelegates.IsDelegate(callback.Type!))
                {
                    // A static method, and a lambda that captures nothing, work on the state.
                    bool usesState = ClrDelegates.Target(callback) is not { Type: { } target } || ClrClosures.IsShared(target);
                    ClrObject called = usesState && helper.TryReadObjectField("_state", out ClrObject state) ? state : callback;
                    if (called is { IsValid: true, Type: not null } && _graph.NodeOf(called.Address) is >= 0 and var node)
                    {
                        handlers.Add(new ListedHandler(array, wait, called, node, [wait]));
                    }
                }
            }
        }

        return handlers.Count >= _minHandlers
            ? new Found(_graph.Address(arrays[0]), _graph.Address(arrays[0]), arrays, handlers, handlers.Count, SubscriptionKind.Waits, [], IsLoose: false)
            : null;
    }

    // The handlers in an array; null when it is no list of handlers. An array of something else is told by its first items.
    private Found? Handlers(int array)
    {
        int[] items = _graph.Graph.Successors(array).ToArray();
        string type = _graph.Type(array)?.DisplayName ?? "";
        string? library = _graph.Type(array)?.ComponentType is { IsValueType: true } entry ? MetadataNames.MissingFileOf(entry) : null;
        bool messenger = type.Contains(Recipient, StringComparison.Ordinal) || MessengerFiles.Contains(library);
        List<ListedHandler> handlers = [];
        HashSet<ulong> inside = [];
        HashSet<int> read = [];
        bool loose = false;
        int registered = 0;
        for (int i = 0; i < items.Length; i++)
        {
            if (i == Sample && handlers.Count == 0)
            {
                return null;
            }

            // The key and the value of an entry can be the same object.
            int item = items[i];
            if (!read.Add(item))
            {
                continue;
            }

            int before = handlers.Count;
            if (messenger && (Kind(item) == TypeKind.Other || (Kind(item) == TypeKind.Unnamed && MetadataNames.MissingFileOf(_graph.Type(item)!) != library)))
            {
                handlers.Add(new ListedHandler(array, item, _heap.GetObject(_graph.Address(item)), item));
            }
            else
            {
                handlers.AddRange(ThroughLinks(array, item, inside));
                loose |= handlers.Count > before && Kind(item) == TypeKind.Library;
            }

            registered += handlers.Count > before ? 1 : 0;
        }

        return registered >= _minHandlers
            ? new Found(
                _graph.Address(array), _graph.Address(array), [array], handlers, registered,
                messenger ? SubscriptionKind.Recipients : type.Contains("System.Reactive.", StringComparison.Ordinal) || type.StartsWith("System.IObserver<", StringComparison.Ordinal) ? SubscriptionKind.Observers : SubscriptionKind.Handlers,
                inside,
                loose,
                messenger ? null : inside.Select(address => _graph.Type(_graph.NodeOf(address))).OfType<ClrType>().Where(type => KindOf(type) == TypeKind.Unnamed).Select(MetadataNames.MissingFileOf).FirstOrDefault())
            : null;
    }

    // The delegates that an item of a list leads to through objects that stand between them and that only the item keeps
    // alive. A delegate that calls one of these is their own.
    private IEnumerable<ListedHandler> ThroughLinks(int array, int item, HashSet<ulong> inside)
    {
        if (Kind(item) == TypeKind.Delegate)
        {
            return Single(item, item).Select(d => new ListedHandler(array, item, d.Delegate, d.Witness));
        }

        if (Kind(item) is not (TypeKind.Link or TypeKind.Array or TypeKind.Library or TypeKind.Unnamed))
        {
            return [];
        }

        // Other parts of the library can have the object too, as a listener has the instruments it reads. So the delegate
        // is what it keeps, whoever has the object itself.
        bool isLoose = Kind(item) == TypeKind.Library;
        List<(int Node, int Witness)> links = [(item, item)];
        HashSet<int> seen = [item];
        List<(int Link, int Node, int Witness)> delegates = [];
        for (int next = 0; next < links.Count && links.Count <= MaxLinks; next++)
        {
            (int node, int witness) = links[next];

            // A library that keeps a delegate with a result calls it for that, as an instrument that is read again and again does.
            bool isLibrary = Kind(node) == TypeKind.Library;
            foreach (int child in _graph.Graph.Successors(node))
            {
                TypeKind kind = Kind(child);
                bool isDelegate = kind == TypeKind.Delegate || (isLibrary && kind == TypeKind.Factory);
                if (!(isDelegate || kind is TypeKind.Link or TypeKind.Array or TypeKind.Unnamed || (isLibrary && kind == TypeKind.Library)) || !IsOnlyFor(child, seen) || !seen.Add(child))
                {
                    continue;
                }

                int own = _dominators.Index.IsDeadEnd(child) ? witness : child;
                if (isDelegate)
                {
                    delegates.Add((node, child, own));
                }
                else
                {
                    links.Add((child, own));
                }
            }
        }

        if (delegates.Count == 0)
        {
            return [];
        }

        inside.UnionWith(seen.Select(_graph.Address));
        return
        [
            .. delegates.SelectMany(d => Single(d.Node, isLoose ? d.Node : d.Witness).Select(each => (d.Link, d.Node, each.Delegate, each.Witness)))
                .Where(d => ClrDelegates.Target(d.Delegate) is not { } target || !seen.Contains(_graph.NodeOf(target.Address)))
                .Select(d => isLoose ? new ListedHandler(d.Link, d.Node, d.Delegate, d.Witness) : new ListedHandler(array, item, d.Delegate, d.Witness)),
        ];

        bool IsOnlyFor(int child, HashSet<int> links) => _dominators.Index.IsDeadEnd(child) || (_dominators.Index.KeptNumber(child) >= 0 && links.Contains(_dominators.Index.Dominator(child)));
    }

    // A delegate that calls several others stands for each of them.
    private IEnumerable<(ClrObject Delegate, int Witness)> Single(int node, int witness)
    {
        ClrObject handler = _heap.GetObject(_graph.Address(node));
        return ClrDelegates.Layout(handler.Type!) is { } layout && ClrDelegates.InvocationCount(handler, layout) > 1
            ? ClrDelegates.Invocations(handler, layout).Select(d => (d, _graph.NodeOf(d.Address) is >= 0 and var each && !_dominators.Index.IsDeadEnd(each) ? each : witness))
            : [(handler, witness)];
    }

    // One list for each name: a messenger has a map of recipients for each type of message, and many objects of a type can
    // each have a list in the same field.
    private List<HandlerList> Named(List<Found> found)
    {
        using var holders = new HeapHolders(_heap, _dominators, _cancellationToken);
        return
        [
            .. found.Select(list => (List: list, Owner: OwnerOf(list, holders)))
                .GroupBy(static l => (l.Owner.Name, l.Owner.IsField, l.List.Kind, l.List.Missing))
                .OrderBy(static g => g.Key.Name, StringComparer.Ordinal).ThenBy(static g => g.Key.Kind)
                .Select(g => new HandlerList(
                    g.Key.Name,
                    g.Key.Kind,
                    g.Key.IsField,
                    g.Key.Kind == SubscriptionKind.Recipients
                        ? g.SelectMany(static l => l.List.Handlers).Select(static h => h.Called.Address).Distinct().Count()
                        : g.Sum(static l => (long)l.List.Registered),
                    g.Select(static l => l.Owner.Address).Distinct().Count(),
                    [.. g.SelectMany(static l => l.List.Handlers)],
                    g.All(static l => l.List.IsLoose),
                    Chains(g.Select(static l => l.List), holders),
                    g.Key.Missing)),
        ];
    }

    private static Dictionary<int, RootChain> Chains(IEnumerable<Found> lists, HeapHolders holders)
    {
        Dictionary<int, RootChain> chains = [];
        foreach (Found list in lists)
        {
            if (holders.ChainTo(list.Container) is { } chain)
            {
                foreach (int node in list.Lists.Concat(list.Handlers.Select(static h => h.List)))
                {
                    chains[node] = chain;
                }
            }
        }

        return chains;
    }

    // The field that has the list: the nearest one of an object that is more than a part of it. The objects between the list
    // and its handlers often point back at it, and a token is a copy that many objects have.
    private (string Name, bool IsField, ulong Address) OwnerOf(Found list, HeapHolders holders)
    {
        if (list.Kind == SubscriptionKind.Waits)
        {
            return (RegisteredWaits, false, list.Address);
        }

        ulong address = list.Address;
        HashSet<ulong> subscribers = [.. list.Handlers.Select(static h => h.Called.Address)];
        string? nearest = null;
        for (int i = 0; i < MaxOwners; i++)
        {
            HeapHolder? owner = holders.Of(address)
                .Where(h => !list.Inside.Contains(h.Referrer) && !subscribers.Contains(h.Referrer))
                .GroupBy(static h => h.Field, StringComparer.Ordinal)
                .OrderBy(g => g.First() is { Referrer: not 0 } copy && _heap.FieldTo(copy.Referrer, address)?.Type?.DisplayName == CancellationToken)
                .ThenByDescending(static g => g.First().Referrer == 0)
                .ThenByDescending(static g => ClrTasks.IsProgramMethod(g.Key))
                .ThenBy(static g => g.Count())
                .Select(static g => (HeapHolder?)g.First())
                .FirstOrDefault();
            if (owner is not { } holder)
            {
                // An item of another collection, such as the list of handlers for one type of message.
                if (holders.ArrayWith(address) is not { } array)
                {
                    break;
                }

                address = array;
                continue;
            }

            nearest = holder.Field;
            if (holder.Referrer == 0 || !PartPrefixes.Any(p => _heap.TypeOf(holder.Referrer).StartsWith(p, StringComparison.Ordinal)))
            {
                return (holder.Field, true, address);
            }

            address = holder.Referrer;
        }

        return nearest is null ? ($"a {_heap.TypeOf(address)}", false, address) : (nearest, true, address);
    }

    private TypeKind Kind(int node) => _graph.TypeNumber(node) is >= 0 and var number ? _kinds[number] : TypeKind.Other;

    private TypeKind KindOf(ClrType type)
    {
        string name = type.DisplayName ?? "";
        if (type.IsArray)
        {
            return name == $"{RegisteredWait}[]" ? TypeKind.Waits : TypeKind.Array;
        }

        if (ClrDelegates.IsDelegate(type))
        {
            return name.StartsWith("System.Func<", StringComparison.Ordinal) && !name.EndsWith("System.Threading.Tasks.Task>", StringComparison.Ordinal) && !name.EndsWith("System.Threading.Tasks.ValueTask>", StringComparison.Ordinal)
                ? TypeKind.Factory
                : TypeKind.Delegate;
        }

        if (name == RegisteredWait)
        {
            return TypeKind.Library;
        }

        return name == CallbackNode ? TypeKind.Callback
            : QueuePrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)) ? TypeKind.Queue
            : _heap.IsContainer(type) || IsNamedForSubscriptions(WithoutArguments(name)) ? TypeKind.Link
            : MetadataNames.MissingFileOf(type) is not null && !ClrClosures.IsClosure(type) && !ClrClosures.IsShared(type) ? TypeKind.Unnamed
            : type.ContainsPointers && !ClrTasks.IsProgramMethod(name) && !ClrTasks.IsTask(type) && !name.StartsWith("System.Lazy<", StringComparison.Ordinal) ? TypeKind.Library
            : TypeKind.Other;
    }

    /// <summary>Whether a type or a field is called by a word for a subscription or for what has them.</summary>
    public static bool IsNamedForSubscriptions(string name) => SubscriptionWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

    // Task<OrderHandler> is not a handler.
    private static string WithoutArguments(string name)
    {
        if (!name.Contains('<', StringComparison.Ordinal))
        {
            return name;
        }

        Span<char> kept = name.Length <= 512 ? stackalloc char[name.Length] : new char[name.Length];
        int length = 0;
        int depth = 0;
        foreach (char c in name)
        {
            depth -= c == '>' ? 1 : 0;
            if (depth == 0 && c is not ('<' or '>'))
            {
                kept[length++] = c;
            }

            depth += c == '<' ? 1 : 0;
        }

        return new string(kept[..length]);
    }

    /// <param name="Address">The object to name the list by: the array, or the cancellation token source.</param>
    /// <param name="Container">The object that leads to all of its items: the array, or what has the first item of a linked list.</param>
    /// <param name="Lists">The nodes that make the list: what they reference are its items.</param>
    /// <param name="Handlers">What its items call.</param>
    /// <param name="Registered">How many of its items call something.</param>
    /// <param name="Kind">What it is.</param>
    /// <param name="Inside">The objects between the list and the delegates.</param>
    /// <param name="IsLoose">As in <see cref="HandlerList"/>.</param>
    /// <param name="Missing">As in <see cref="HandlerList"/>.</param>
    private sealed record Found(
        ulong Address, ulong Container, IReadOnlyList<int> Lists, List<ListedHandler> Handlers, int Registered, SubscriptionKind Kind, HashSet<ulong> Inside, bool IsLoose, string? Missing = null);
}
