// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0106: many dropped HttpClient handlers had connection pools of their own to one origin, so none shared its connections.</summary>
internal sealed class HttpClientMisuseRule : IRule
{
    // A few dropped handlers per origin are normal: a program that replaces its handler now and then drops the old one,
    // and each part of a program may have a client of its own. This many are handlers made per use.
    private const int MinHandlers = 20;

    private const int MaxMethods = 3;

    // Running calls of one method that hold this many different handlers to one origin make a handler for each call.
    private const int MinHandlersPerMethod = 2;

    // A running method holds its client through the call of System.Net.Http it awaits, which is followed: a release build
    // does not keep a local in the state machine when the method does not use it after the await.
    private const string HttpNamespace = "System.Net.Http.";

    // The objects read, at most, to find the clients that the awaited calls of System.Net.Http hold.
    private const int MaxAwaitedObjects = 256;

    // More handlers in use to one origin than a program has for a few users or settings.
    private const int NotableInUse = 50;

    // The handlers, at most, whose places in the program are looked up to name the one that holds the most.
    private const int SampledHandlers = 20;

    private const int CancellationInterval = 4096;

    // The field of a state machine that holds the object an instance method runs for.
    private const string CapturedThis = "<>4__this";

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0106",
        Title = "HttpClient created per use",
        Problem = "http-client-misuse",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        FindsWhatIsMissing = true,
        Libraries = ["Microsoft.Extensions.Http.dll"],
        Description =
            $"Reports an origin to which {MinHandlers} or more HttpClient handlers that the program dropped each have a "
            + "connection pool of their own: the sign of a new HttpClient, or a new handler, for each use. A handler's "
            + "connections serve only its own requests, so each new handler opens new connections: every request pays for a "
            + "new TCP connection and TLS handshake, and the connections left behind hold sockets, and ports in TIME_WAIT, "
            + "until the process runs out of them. A gRPC channel makes a handler of its own, so a new GrpcChannel for each call "
            + "does the same, and is reported apart. A handler counts as dropped when nothing references its last stage, the "
            + "HttpConnectionHandler, any more and that stage is still in generation 0 or 1, or when only its idle "
            + "connections keep it, or its pool manager, live, which they do until they have been idle for the pool's idle "
            + "timeout. A handler in use may be shared, and so may one whose connection serves a request, such as a "
            + "response the program still reads; a dropped one in generation 2 lived long before it was dropped, as a "
            + "handler replaced now and then does. Handlers that IHttpClientFactory rotated out do not count, nor do "
            + "handlers that never reuse a connection, as ClientWebSocket's; handlers that connect as different users, with "
            + "credentials or client certificates of their own, are kept apart on purpose and are counted only with "
            + "handlers that connect the same way. A garbage collection frees the dropped handlers, so a dump taken right "
            + $"after one can miss the problem. At most {MaxFindings} findings, largest first; each also counts the handlers "
            + "to that origin still in use, and names the program's async methods whose running calls, or the "
            + "System.Net.Http calls they await, hold two or more different ones of them. It also "
            + $"reports a table that keeps {MinHandlers} or more handlers to one origin, but whose keys never match, so that no "
            + "look-up finds the client made before: half of them or more have the same content as another one, and handlers in use "
            + "of which nearly all opened a connection, used it for a moment and left it idle since, as those of finished work do. .NET Framework, "
            + "whose HttpClient pools connections in another way, is not checked, so the problem is not ruled out there.",
        MessageFormat = CompositeFormat.Parse("{0} HttpClient handlers, each with its own connection pool to {1}, were dropped: a handler made for each use, whose connections no other request reuses."),
        OtherMessageFormats = [Channels, LostClients.Message, UsedOnceClients.Message, UsedOnceClients.ChannelsMessage],
    };

    private static readonly CompositeFormat Channels =
        CompositeFormat.Parse("{0} GrpcChannel objects, each with its own connection pool to {1}, were dropped: a channel made for each use, whose connections no other call reuses.");

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        // A pool in memory the dump lacks would be missed.
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        if (context.IsNetFramework)
        {
            return RuleContext.RuntimeNotSupported(".NET Framework's HttpClient keeps its connections in service points, which this check does not read, so HttpClient misuse is not ruled out.");
        }

        HttpPools found = ClrHttp.Pools(context.Instances);
        if (found.Pools.Count == 0 && found.Unreadable > 0)
        {
            throw new InvalidOperationException($"None of the {Count(found.Unreadable)} HTTP connection pools has the fields this version reads.");
        }

        if (found.Pools.Count == 0)
        {
            return new RuledOut("No HTTP connection pool is in the heap.");
        }

        // Without its stages, every handler would look dropped or freed, also the ones in use.
        HttpStages stages = ClrHttp.Stages(context.Instances);
        if (stages.ByManager.Count == 0 && stages.Unreadable > 0)
        {
            throw new InvalidOperationException($"None of the {Count(stages.Unreadable)} HTTP handler stages has the fields this version reads.");
        }

        if (stages.ByManager.Count == 0 && !ClrHttp.StageTypeLoaded(context.Runtime))
        {
            throw new InvalidOperationException("The heap has HTTP connection pools, but the runtime has none of the handler stages this version reads.");
        }

        HeapGraph heap = context.Heap;
        ClrHeap clrHeap = context.Runtime.Heap;
        RotatedHandlers rotated = ClrHttp.RotatedFactoryManagers(context.Instances);
        // A pool without the connection counts this version reads, as an older runtime's may lack, leaves its handler
        // to the generation of its stage.
        Dictionary<ulong, ConnectionUse> uses = [];
        int uncounted = 0;
        foreach (HttpPool pool in found.Pools)
        {
            ref ConnectionUse use = ref CollectionsMarshal.GetValueRefOrAddDefault(uses, pool.Manager.Address, out _);
            ConnectionUse? poolUse = ClrHttp.Use(pool.Pool);
            uncounted += poolUse is null ? 1 : 0;
            use = (ConnectionUse)Math.Max((int)use, (int)(poolUse ?? ConnectionUse.Unknown));
        }

        HashSet<ulong> onlyConnections = KeptByConnections(context, found.Pools, uses, stages, cancellationToken);
        HashSet<ulong> channels = ClrHttp.ChannelManagers(context.Instances);
        Dictionary<ulong, Handler> handlers = [];
        Dictionary<(string Origin, string Identity, bool OfChannels), Group> groups = [];
        foreach (HttpPool pool in found.Pools)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ref Handler handler = ref CollectionsMarshal.GetValueRefOrAddDefault(handlers, pool.Manager.Address, out bool seen);
            if (!seen)
            {
                handler = Classify(pool.Manager, uses[pool.Manager.Address], onlyConnections.Contains(pool.Manager.Address), rotated.Managers, stages, heap, clrHeap);
            }

            if (handler.State is State.Dropped or State.InUse)
            {
                Group group = CollectionsMarshal.GetValueRefOrAddDefault(groups, (pool.Origin, handler.Identity, channels.Contains(pool.Manager.Address)), out _) ??= new();
                (handler.State == State.Dropped ? group.Dropped : group.InUse).Add(pool.Manager.Address);
            }
        }

        if (handlers.Values.All(static h => h.State == State.Unreadable))
        {
            throw new InvalidOperationException($"None of the {Count(handlers.Count)} HTTP handlers has the settings this version reads.");
        }

        var ranked = groups.Where(static g => g.Value.Dropped.Count > 0)
            .Select(static g => (g.Key.Origin, g.Key.Identity, g.Key.OfChannels, g.Value))
            .OrderByDescending(static g => g.Value.Dropped.Count)
            .ThenBy(static g => g.Origin, StringComparer.Ordinal)
            .ThenBy(static g => g.Identity, StringComparer.Ordinal)
            .ThenBy(static g => g.OfChannels)
            .ToList();
        var reported = ranked.TakeWhile(static g => g.Value.Dropped.Count >= MinHandlers).Take(MaxFindings).ToList();
        var unreadable = new Unreadable(found.Unreadable + uncounted, stages.Unreadable, handlers.Values.Count(static h => h.State == State.Unreadable), rotated.Unreadable);
        List<Finding> kept =
        [
            .. LostClients.Find(
                context,
                [.. groups.SelectMany(g => g.Value.InUse.SelectMany(m => stages.ByManager.GetValueOrDefault(m) ?? []).Select(s => (g.Key.Origin, s.Address)))],
                MinHandlers,
                cancellationToken).Take(MaxFindings - reported.Count),
        ];

        // An origin whose dropped handlers are reported, or whose clients a table loses, has its cause.
        HashSet<string> named = [.. reported.Select(static g => g.Origin)];
        if (kept.Count == 0)
        {
            kept.AddRange(UsedOnceClients.Find(
                context, found.Pools, groups.Where(g => !named.Contains(g.Key.Origin)).Select(static g => (g.Key.Origin, g.Key.OfChannels, g.Value.InUse)), stages, cancellationToken)
                .Take(MaxFindings - reported.Count));
        }

        if (reported.Count + kept.Count == 0)
        {
            string notFound = NotFound(ranked.Count == 0 ? null : (ranked[0].Origin, ranked[0].Value.Dropped.Count), handlers.Values, unreadable);
            return ManyInUse(context, groups.Select(static g => (g.Key.Origin, g.Value.InUse)), stages, cancellationToken) is var (many, place)
                ? new RuledOut($"{notFound} {many}") { Notable = many, Subjects = place is null ? [] : [place.Subject] }
                : new RuledOut(notFound);
        }

        Dictionary<ulong, List<int>> groupsOf = [];
        for (int i = 0; i < reported.Count; i++)
        {
            foreach (ulong manager in reported[i].Value.InUse)
            {
                (CollectionsMarshal.GetValueRefOrAddDefault(groupsOf, manager, out _) ??= []).Add(i);
            }
        }

        Dictionary<int, Dictionary<string, HashSet<ulong>>> methods = RunningMethods(context, groupsOf, cancellationToken);
        // The clients whose key is lost come with evidence of their own.
        List<string> caveatIds = reported.Count > 0 ? [.. StackGapEvidence(context, heap)] : [];

        // A handler that cannot be read is missed, and a rotated one whose record cannot be read is counted as dropped.
        if (reported.Count > 0 && unreadable.Total > 0)
        {
            caveatIds.Add(context.AddEvidence(new CounterEvidence
            {
                Title = $"{unreadable} could not be read, so a count may miss handlers, or include rotated ones",
                Name = "unreadable-http-objects",
                Value = unreadable.Total,
                Unit = CounterUnit.Count,
            }));
        }

        Confidence confidence = GivenStackGaps(unreadable.Total > 0 ? Confidence.Medium : Confidence.High, heap.UnscannedStacks);
        string? doubt = DoubtGivenStackGaps(
            unreadable.Total > 0 ? $"{unreadable} could not be read, so a count may miss handlers, or include rotated ones." : null,
            heap.UnscannedStacks);
        return new Detected([.. reported.Select((g, i) => Report(context, g.Origin, g.Identity, g.OfChannels, g.Value, methods.GetValueOrDefault(i), caveatIds, confidence, doubt)), .. kept]);
    }

    // A client for each of many users, or one that finished work still keeps: the dump does not tell which, but each has
    // its own connections either way.
    private static (string Fact, ProgramPlace? Place)? ManyInUse(
        RuleContext context, IEnumerable<(string Origin, HashSet<ulong> Managers)> inUse, HttpStages stages, CancellationToken cancellationToken)
    {
        (string? origin, ulong[] managers) = inUse.GroupBy(static g => g.Origin, static g => g.Managers)
            .Select(static g => (Origin: g.Key, Managers: g.SelectMany(static m => m).Distinct().ToArray()))
            .OrderByDescending(static g => g.Managers.Length).ThenBy(static g => g.Origin, StringComparer.Ordinal).FirstOrDefault();
        if (origin is null || managers.Length < NotableInUse)
        {
            return null;
        }

        using var holders = new HeapHolders(context.Heap, context.Dominators, cancellationToken);
        ProgramPlace? place = managers.SelectMany(m => stages.ByManager.GetValueOrDefault(m) ?? [])
            .Where(s => context.Heap.IsLive(s.Address))
            .Select(s => holders.ChainTo(s.Address) is { } chain ? ProgramPlace.On(context.Heap, chain) : null)
            .Take(SampledHandlers).OfType<ProgramPlace>()
            .CountBy(static p => p).OrderByDescending(static p => p.Value).ThenBy(static p => p.Key.Name, StringComparer.Ordinal).FirstOrDefault().Key;
        return ($"{Count(managers.Length)} HttpClient handlers in use each have their own connection pool to {origin}{(place is null ? "" : $", held through {place.Name}")}.", place);
    }

    /// <summary>
    /// The pool managers of the live handlers that nothing but their own connections keeps: every path from a root to the
    /// handler's last stage goes through its connections, a stream one of them reads, or its pools. The manager's settings
    /// hold the program's callbacks, which can lead back to the program's handler: the certificate callback that every
    /// <c>HttpClientHandler</c> sets does, and so does a <c>ConnectCallback</c> of an object that holds the handler, as a
    /// gRPC channel's. A handler with a connection that serves a request is not among them.
    /// </summary>
    private static HashSet<ulong> KeptByConnections(
        RuleContext context, IReadOnlyList<HttpPool> pools, Dictionary<ulong, ConnectionUse> uses, HttpStages stages, CancellationToken cancellationToken)
    {
        Dictionary<ulong, ulong[]> live = [];
        foreach ((ulong manager, ConnectionUse use) in uses)
        {
            if (use != ConnectionUse.Serving && stages.ByManager.TryGetValue(manager, out List<ClrObject>? own) &&
                own.Select(static s => s.Address).Where(context.Heap.IsLive).ToArray() is { Length: > 0 } alive)
            {
                live.Add(manager, alive);
            }
        }

        if (live.Count == 0)
        {
            return [];
        }

        ReferenceGraph graph = context.Dominators.Graph;
        IEnumerable<int> connections = pools.Where(p => live.ContainsKey(p.Manager.Address))
            .SelectMany(ClrHttp.ConnectionSide)
            .Select(o => graph.NodeOf(o.Address))
            .Where(static node => node >= 0);
        NodeSet byOthers = graph.Graph.ReachedWithout(connections, cancellationToken);
        return [.. live.Where(m => !m.Value.Any(stage => byOthers.Contains(graph.NodeOf(stage)))).Select(static m => m.Key)];
    }

    /// <summary>Whether a handler counts, from its pool manager, its connections and the last stage of its handler, and who it connects as.</summary>
    private static Handler Classify(ClrObject manager, ConnectionUse use, bool onlyConnections, IReadOnlySet<ulong> rotated, HttpStages stages, HeapGraph heap, ClrHeap clrHeap)
    {
        if (rotated.Contains(manager.Address))
        {
            return new Handler(State.Rotated, string.Empty);
        }

        if (ClrHttp.Settings(manager) is not { } settings || ClrHttp.NeverReuses(settings) is not { } neverReuses)
        {
            return new Handler(State.Unreadable, string.Empty);
        }

        if (neverReuses)
        {
            return new Handler(State.NeverReuses, string.Empty);
        }

        // Nothing on the side of the connections references a stage, so a stage that is gone went with the program's
        // handler, unless it is one that could not be read.
        bool managerLive = heap.IsLive(manager.Address);
        if (!stages.ByManager.TryGetValue(manager.Address, out List<ClrObject>? own))
        {
            if (stages.Unreadable > 0)
            {
                return new Handler(State.StageUnreadable, string.Empty);
            }

            if (!managerLive)
            {
                return new Handler(State.Freed, string.Empty);
            }

            own = [];
        }

        if (ClrHttp.Identity(settings) is not { } identity)
        {
            return new Handler(State.Unreadable, string.Empty);
        }

        if (!onlyConnections && own.Exists(stage => heap.IsLive(stage.Address)))
        {
            return new Handler(State.InUse, identity);
        }

        // Only connections keep a live manager whose handler is dropped. One that serves a request, such as a response the
        // program still reads, is the handler in use. Idle ones close once they have been idle for the pool's idle timeout,
        // so the program dropped the handler within that time, whatever its generation.
        if (managerLive && use is ConnectionUse.Serving or ConnectionUse.Idle)
        {
            return new Handler(use == ConnectionUse.Serving ? State.InUse : State.Dropped, identity);
        }

        // A garbage collection frees the dead objects of the generations it collects, so a dead object in generation 2
        // was alive at the collection that promoted it there: the handler lived long before it was dropped.
        return own.Count == 0 ? new Handler(State.Freed, string.Empty)
            : own.Exists(stage => clrHeap.GetSegmentByAddress(stage.Address)?.GetGeneration(stage.Address) is Generation.Generation0 or Generation.Generation1)
                ? new Handler(State.Dropped, identity)
                : new Handler(State.LivedLong, string.Empty);
    }

    private static string NotFound((string Origin, int Dropped)? most, IEnumerable<Handler> handlers, Unreadable unreadable)
    {
        StringBuilder message = new(most is var (origin, dropped)
            ? $"At most {Count(dropped)} dropped HttpClient {(dropped == 1 ? "handler that connects" : "handlers that connect")} the same way {(dropped == 1 ? "has" : "have")} a connection pool to one origin, {origin}; a finding needs {MinHandlers}."
            : "No dropped HttpClient handler has a connection pool in the heap.");
        Dictionary<State, int> states = handlers.CountBy(static h => h.State).ToDictionary();
        int withIdentity = handlers.Count(static h => h is { State: State.Dropped, Identity.Length: > 0 });
        if (withIdentity > 0)
        {
            message.Append(CultureInfo.InvariantCulture, $" {Count(withIdentity)} of the dropped handlers connect as a user or with a client certificate, and are counted only with handlers that connect the same way.");
        }

        Append(State.InUse, "in use", "since a handler in use may be shared");
        Append(State.LivedLong, "dropped in generation 2", "since they lived long before they were dropped, as a handler replaced now and then does");
        Append(State.Freed, "that a garbage collection already freed", null);
        Append(State.NeverReuses, "that never reuse a connection, as ClientWebSocket's,", null);
        Append(State.Rotated, "that IHttpClientFactory rotated out", null);
        AppendUnreadable(unreadable.Handlers, "handler's settings", "handlers' settings");
        AppendUnreadable(unreadable.Pools, "connection pool", "connection pools");
        AppendUnreadable(unreadable.Stages, "handler stage", "handler stages");
        AppendUnreadable(unreadable.RotatedRecords, "record of a handler that IHttpClientFactory rotated out", "records of handlers that IHttpClientFactory rotated out");
        return message.ToString();

        void Append(State state, string which, string? why)
        {
            if (states.GetValueOrDefault(state) is var count and > 0)
            {
                message.Append(CultureInfo.InvariantCulture, $" {Count(count)} {(count == 1 ? "handler" : "handlers")} {which} {(count == 1 ? "was" : "were")} not counted{(why is null ? "." : $", {why}.")}");
            }
        }

        void AppendUnreadable(int count, string one, string many)
        {
            if (count > 0)
            {
                message.Append(CultureInfo.InvariantCulture, $" {Count(count)} {(count == 1 ? one : many)} could not be read.");
            }
        }
    }

    /// <summary>
    /// For each reported group, by its index, the async methods still running that hold an <c>HttpClient</c>, or a
    /// handler, in use in the group, with the handlers their calls hold. A method holds a client when its state machine
    /// references it, or when the call of <c>System.Net.Http</c> it awaits does: a client that the method does not use
    /// after the await is not kept in its own state machine. For a method that runtime async runs, its continuation
    /// stands for the state machine.
    /// </summary>
    private static Dictionary<int, Dictionary<string, HashSet<ulong>>> RunningMethods(RuleContext context, Dictionary<ulong, List<int>> groupsOf, CancellationToken cancellationToken)
    {
        Dictionary<int, Dictionary<string, HashSet<ulong>>> methods = [];
        Dictionary<ClrType, TypeKind> kinds = [];
        HeapGraph heap = context.Heap;
        HashSet<ulong> seen = [];
        Queue<ClrObject> pending = [];
        HashSet<ulong> owned = [];
        List<(string Method, string Owner, ulong Manager, List<int> Groups)> ownerless = [];
        foreach (ClrObject task in context.Instances.Of(InstanceKind.Task))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // .NET's own methods, such as System.Net.Http.Json's, which holds the client it reads with, are not named: the
            // method to name is the program's. A completed call keeps its result, such as a client it returned, but runs no more.
            if (!heap.IsLive(task.Address) || task.Type is not { } taskType || ClrTasks.State(task) is not { } state || (state & ClrTasks.Completed) != 0)
            {
                continue;
            }

            TypeKind kind = KindOf(taskType);
            if (kind.AsyncMethod is { } method)
            {
                if (ClrTasks.IsProgramMethod(method))
                {
                    AddHeld(method, Instance(task), null, () => Enqueue(task));
                }
            }
            else if (kind.RuntimeAsync && context.RuntimeAsync.Of(task) is { } call)
            {
                for (int i = 0; i < call.Methods.Count; i++)
                {
                    if (call.Methods[i] is { Name: { } name, IsAsync: true } suspended && ClrTasks.IsProgramMethod(name))
                    {
                        int position = i;
                        ClrObject? instance = Instance(suspended);
                        string? owner = instance is null && suspended.Method is { } running && (running.Attributes & MethodAttributes.Static) == 0 ? running.Type.DisplayName : null;
                        AddHeld(name, instance, owner, () =>
                        {
                            Enqueue(suspended.Continuation);
                            EnqueueAwaited(call, position);
                        });
                    }
                }
            }
        }

        if (ownerless.Count > 0)
        {
            HashSet<(string Owner, ulong Manager)> kept = KeptByObjectsOf([.. ownerless.Select(static h => h.Owner)]);
            foreach ((string method, string owner, ulong manager, List<int> groups) in ownerless)
            {
                if (!kept.Contains((owner, manager)))
                {
                    Add(method, manager, groups);
                }
            }
        }

        return methods;

        // The handlers a method holds, but for those of the object it runs for: runsFor, or when the dump does not say which
        // object that is, any object of the type named ownerType, which the caller sorts out.
        void AddHeld(string method, ClrObject? runsFor, string? ownerType, Action start)
        {
            // The handlers of the object a method runs for belong to that object when something else references it too, as
            // a route of a reverse proxy keeps a handler for its cluster; an object that only the call references was made for it.
            owned.Clear();
            if (runsFor is { IsValid: true } instance && !heap.HasSingleReferrer(instance.Address))
            {
                owned.UnionWith(ManagersOf(instance));
            }

            foreach (ClrObject handler in Held(start))
            {
                if (ClrHttp.Manager(handler) is not { } manager || owned.Contains(manager.Address) || !groupsOf.TryGetValue(manager.Address, out List<int>? groups))
                {
                    continue;
                }

                if (ownerType is not null)
                {
                    ownerless.Add((method, ownerType, manager.Address, groups));
                    continue;
                }

                Add(method, manager.Address, groups);
            }
        }

        void Add(string method, ulong manager, List<int> groups)
        {
            foreach (int group in groups)
            {
                Dictionary<string, HashSet<ulong>> held = CollectionsMarshal.GetValueRefOrAddDefault(methods, group, out _) ??= new(StringComparer.Ordinal);
                (CollectionsMarshal.GetValueRefOrAddDefault(held, method, out _) ??= []).Add(manager);
            }
        }

        // The pool managers of the clients and handlers that an object is or references.
        IEnumerable<ulong> ManagersOf(ClrObject instance)
        {
            foreach (ClrObject handler in instance.EnumerateReferences(carefully: true).Prepend(instance))
            {
                if (handler.Type is { } type && KindOf(type).LeadsToManager && ClrHttp.Manager(handler) is { } manager)
                {
                    yield return manager.Address;
                }
            }
        }

        // The continuation of a method that runtime async runs keeps the object the method runs for only when the method
        // uses it after the await. When it does not, that object is alive only while something else references it, so a
        // live object of the method's type that references a handler keeps it whoever calls the method.
        HashSet<(string Owner, ulong Manager)> KeptByObjectsOf(HashSet<string> owners)
        {
            HashSet<(string, ulong)> kept = [];
            Dictionary<ClrType, string[]> ownersOf = [];
            long count = 0;
            foreach (ClrObject obj in context.Runtime.Heap.EnumerateObjects(carefully: true))
            {
                if (++count % CancellationInterval == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (obj.Type is not { } type)
                {
                    continue;
                }

                if (!ownersOf.TryGetValue(type, out string[]? names))
                {
                    ownersOf[type] = names = [.. owners.Where(name => ClrMapping.IsOrDerivesFrom(type, name))];
                }

                if (names.Length > 0 && heap.IsLive(obj.Address))
                {
                    kept.UnionWith(ManagersOf(obj).SelectMany(manager => names.Select(owner => (owner, manager))));
                }
            }

            return kept;
        }

        TypeKind KindOf(ClrType type)
        {
            ref TypeKind kind = ref CollectionsMarshal.GetValueRefOrAddDefault(kinds, type, out bool known);
            if (!known)
            {
                kind = new TypeKind(type.DisplayName is { } name ? ClrTasks.AsyncMethod(name) : null, ClrHttp.IsInvokerOrHandler(type), ClrTasks.IsRuntimeAsyncTask(type));
            }

            return kind;
        }

        // The clients and handlers a running method holds, itself or through the calls of System.Net.Http it awaits.
        IEnumerable<ClrObject> Held(Action start)
        {
            seen.Clear();
            pending.Clear();
            start();
            for (int read = 0; read < MaxAwaitedObjects && pending.TryDequeue(out ClrObject next); read++)
            {
                if (!seen.Add(next.Address) || next.Type is not { } type)
                {
                    continue;
                }

                TypeKind kind = KindOf(type);
                if (kind.LeadsToManager)
                {
                    yield return next;
                }
                else if (kind.AsyncMethod?.StartsWith(HttpNamespace, StringComparison.Ordinal) == true)
                {
                    Enqueue(next);
                }
                else if (kind.RuntimeAsync && context.RuntimeAsync.Of(next) is { } call)
                {
                    EnqueueAwaited(call, call.Methods.Count);
                }
            }
        }

        // A task's continuation is its caller, which is not followed: a method of the program that System.Net.Http awaits,
        // such as an HttpContent's SerializeToStreamAsync, would hold the client of the request through it. In a debug
        // build the state machine is a class of its own, which holds the locals.
        // A continuation of a runtime-async call leads to its caller's through Next.
        void Enqueue(ClrObject box)
        {
            seen.Add(box.Address);
            string callerField = box.Type is { } type && ClrTasks.IsRuntimeAsyncContinuation(type) ? "Next" : "m_continuationObject";
            ulong caller = box.TryReadObjectField(callerField, out ClrObject continuation) ? continuation.Address : 0;
            IEnumerable<ClrObject> references = box.TryReadObjectField("StateMachine", out ClrObject stateMachine) && stateMachine.IsValid
                ? box.EnumerateReferences(carefully: true).Concat(stateMachine.EnumerateReferences(carefully: true))
                : box.EnumerateReferences(carefully: true);
            foreach (ClrObject reference in references)
            {
                if (reference.Address != caller)
                {
                    pending.Enqueue(reference);
                }
            }
        }

        // What a method of a runtime-async call awaits, by its position: the methods inside it, while they are of
        // System.Net.Http, are not async, so only return what another call does, or are not named in the dump, then what
        // the innermost of them awaits.
        void EnqueueAwaited(RuntimeAsyncCall call, int position)
        {
            while (--position >= 0)
            {
                if (call.Methods[position] is { Name: { } name, IsAsync: true } && !name.StartsWith(HttpNamespace, StringComparison.Ordinal))
                {
                    return;
                }

                Enqueue(call.Methods[position].Continuation);
            }

            if (call.Awaited is { IsNull: false, IsValid: true })
            {
                pending.Enqueue(call.Awaited);
            }
        }
    }

    /// <summary>The object an async instance method runs for, from its state machine's <c>&lt;&gt;4__this</c>; null for a static method.</summary>
    internal static ClrObject? Instance(ClrObject box)
    {
        if (box.Type?.GetFieldByName("StateMachine") is not { } field)
        {
            return null;
        }

        if (field.IsObjectReference)
        {
            return box.TryReadObjectField("StateMachine", out ClrObject stateMachine) && stateMachine.IsValid &&
                stateMachine.TryReadObjectField(CapturedThis, out ClrObject instance) ? instance : null;
        }

        ClrValueType value = box.ReadValueTypeField(field);
        return value.Type?.GetFieldByName(CapturedThis) is { IsObjectReference: true } ? value.ReadObjectField(CapturedThis) : null;
    }

    /// <summary>
    /// The object an instance method that runtime async runs belongs to: the first of its type that its continuation
    /// keeps, as the continuation's fields have no names; null for a static method, and when it keeps none.
    /// </summary>
    internal static ClrObject? Instance(SuspendedMethod suspended) =>
        suspended.Method is { Type.DisplayName: { } owner } method && (method.Attributes & MethodAttributes.Static) == 0 &&
        suspended.Continuation.EnumerateReferences(carefully: true).FirstOrDefault(o => o.Type is { } type && ClrMapping.IsOrDerivesFrom(type, owner)) is { IsNull: false } instance
            ? instance
            : null;

    private static Finding Report(RuleContext context, string origin, string identity, bool ofChannels, Group group, Dictionary<string, HashSet<ulong>>? methods, List<string> caveatIds, Confidence confidence, string? doubt)
    {
        string count = Count(group.Dropped.Count);
        (string one, string many) = ofChannels ? ("GrpcChannel object", "GrpcChannel objects") : ("HttpClient handler", "HttpClient handlers");
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{count} {many}{SameWay(identity)} with a connection pool to {origin} were dropped",
            Name = "dropped-handlers",
            Value = group.Dropped.Count,
            Unit = CounterUnit.Count,
            Objects = FirstObjects(context.Runtime.Heap, group.Dropped),
        });
        List<string> evidenceIds = [countId];
        if (group.InUse.Count is var inUse and > 0)
        {
            evidenceIds.Add(context.AddEvidence(new CounterEvidence
            {
                Title = $"{Count(inUse)} more {(inUse == 1 ? one : many)}{SameWay(identity)} with a connection pool to {origin} {(inUse == 1 ? "is" : "are")} in use",
                Name = "handlers-in-use",
                Value = inUse,
                Unit = CounterUnit.Count,
                Objects = FirstObjects(context.Runtime.Heap, group.InUse),
            }));
        }

        // A method whose running calls hold different handlers makes one for each call; calls that share one handler do not.
        var running = (methods ?? []).Where(static m => m.Value.Count >= MinHandlersPerMethod)
            .OrderByDescending(static m => m.Value.Count)
            .ThenBy(static m => m.Key, StringComparer.Ordinal)
            .Take(MaxMethods)
            .ToList();
        foreach ((string method, HashSet<ulong> held) in running)
        {
            evidenceIds.Add(context.AddEvidence(new CounterEvidence
            {
                Title = $"Running calls of {method} hold {Count(held.Count)} different {many} in use with a connection pool to {origin}",
                Name = "handlers-held-by-running-method",
                Value = held.Count,
                Unit = CounterUnit.Count,
                Objects = FirstObjects(context.Runtime.Heap, held),
            }));
        }

        evidenceIds.AddRange(caveatIds);
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            confidence,
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = identity.Length == 0 ? origin : $"{origin} (as one user or with one client certificate)", EvidenceId = countId },
            ],
            subjects: [Subject.Type(ofChannels ? ClrHttp.GrpcChannelType : ClrHttp.HttpClientType), .. running.Select(static m => Subject.Method(m.Key))],
            evidenceIds: evidenceIds,
            messageFormat: ofChannels ? Channels : null,
            doubt: doubt);
    }

    // Handlers that connect as a user or with a client certificate are counted only with those that connect the same way.
    private static string SameWay(string identity) => identity.Length == 0 ? string.Empty : " that connect the same way";

    /// <summary>Why a handler counts or not.</summary>
    private enum State
    {
        Dropped,
        InUse,
        LivedLong,
        Freed,
        NeverReuses,
        Rotated,
        Unreadable,

        // No stage of the handler was read, while some stage could not be read: the stage counts as unreadable.
        StageUnreadable,
    }

    /// <summary>A handler, by its pool manager: its state, and who it connects as when it is dropped or in use.</summary>
    private readonly record struct Handler(State State, string Identity);

    /// <summary>What a type is to the search for the clients a running method holds.</summary>
    /// <param name="AsyncMethod">The async method of a state machine box, as a method subject names it; null for any other type.</param>
    /// <param name="LeadsToManager">Whether the type is a client or a handler, whose chain leads to a pool manager.</param>
    /// <param name="RuntimeAsync">Whether the type is the task of a call that runtime async runs.</param>
    private readonly record struct TypeKind(string? AsyncMethod, bool LeadsToManager, bool RuntimeAsync);

    /// <summary>How many objects of each kind the rule could not read.</summary>
    private readonly record struct Unreadable(int Pools, int Stages, int Handlers, int RotatedRecords)
    {
        public int Total => Pools + Stages + Handlers + RotatedRecords;

        /// <summary>Each kind that has any, such as "2 HTTP connection pools and 1 handler stage".</summary>
        public override string ToString()
        {
            List<string> parts = [];
            Add(Pools, "HTTP connection pool", "HTTP connection pools");
            Add(Stages, "handler stage", "handler stages");
            Add(Handlers, "handler's settings", "handlers' settings");
            Add(RotatedRecords, "record of a handler that IHttpClientFactory rotated out", "records of handlers that IHttpClientFactory rotated out");
            return RuleSupport.List(parts);

            void Add(int count, string one, string many)
            {
                if (count > 0)
                {
                    parts.Add(RuleSupport.Count(count, one, many));
                }
            }
        }
    }

    /// <summary>The handlers with a pool to one origin that connect the same way.</summary>
    private sealed class Group
    {
        public HashSet<ulong> Dropped { get; } = [];

        public HashSet<ulong> InUse { get; } = [];
    }
}
