// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>What makes the call of a timer come again and again.</summary>
internal enum TimedCallKind
{
    /// <summary>The timer is periodic.</summary>
    Periodic,

    /// <summary>The timer fires once, and the method it calls starts it again.</summary>
    StartedAgain,

    /// <summary>An async method awaits a <c>PeriodicTimer</c>, so the timer resumes the method instead of calling one.</summary>
    Loop,

    /// <summary>An async method awaits a <c>Task.Delay</c> in a loop.</summary>
    DelayLoop,
}

/// <summary>Something that a timer calls again and again.</summary>
/// <param name="Handler">The delegate or the object it calls, as an item of a list that is the timer itself.</param>
/// <param name="Method">The method; for an async method that awaits the timer in a loop, that one.</param>
/// <param name="Kind">What makes the call come again.</param>
/// <param name="Queue">The object that keeps the timer, whose own keeper is a root: the runtime's queue, or a dispatcher's list.</param>
internal readonly record struct TimedCall(ListedHandler Handler, string? Method, TimedCallKind Kind, ulong Queue)
{
    /// <summary>
    /// The method that runs on <paramref name="subscriber"/>. A lambda that calls a delegate it captured, as a helper such
    /// as <c>Every(interval, action)</c> makes, stands for that delegate's method.
    /// </summary>
    public string? MethodOn(ulong subscriber) =>
        Method ?? (ClrDelegates.IsDelegate(Handler.Called.Type!) ? TimedCalls.MethodOn(Handler.Called, subscriber, depth: 0) : null);
}

/// <summary>Calls of timers, with the async calls that wait for nothing but such a timer.</summary>
/// <param name="Calls">What the timers call.</param>
/// <param name="Loops">The async calls among it and those that await them, as nodes of the reference graph.</param>
internal sealed record TimedCallList(List<TimedCall> Calls, HashSet<int> Loops);

/// <summary>What <see cref="TimedCalls.Find"/> found.</summary>
/// <param name="Repeated">What the timers call again and again.</param>
/// <param name="Undecided">What timers that fire once call, or resume, whose code would show whether it starts them again or loops, but is missing.</param>
/// <param name="Missing">The files of the program with that code, which neither the dump nor this machine has.</param>
/// <param name="Timers">How many of the periodic timers run until something stops them.</param>
/// <param name="Abandoned">The calls that wait for the next time in a loop although the client whose request they serve has gone.</param>
/// <param name="AbandonedNotChecked">How many more requests without a client wait for a delay, in code of <c>Missing</c> that would show whether it loops.</param>
internal sealed record TimedCallsFound(TimedCallList Repeated, TimedCallList Undecided, IReadOnlyCollection<string> Missing, int Timers, IReadOnlyList<AbandonedRequest> Abandoned, int AbandonedNotChecked);

/// <summary>A request whose client has gone, which the program still works on in a loop.</summary>
/// <param name="Request">The web server's object for the connection or stream.</param>
/// <param name="Call">The call that loops.</param>
/// <param name="Method">Its method.</param>
/// <param name="IsDelay">Whether it awaits a delay, rather than a periodic timer.</param>
internal readonly record struct AbandonedRequest(ClrObject Request, ClrObject Call, string Method, bool IsDelay);

/// <summary>
/// Reads what timers call again and again: the periodic ones of the runtime's queues, whichever class of .NET or of Rx the
/// program made them with, those that fire once but whose method starts them again or waits in a loop, and those of a
/// desktop dispatcher. A timer that the garbage collector stops, as it does one whose <c>System.Threading.Timer</c>
/// nothing references, is left out.
/// </summary>
internal sealed class TimedCalls
{
    // Delegates and closures nest this deep at most in practice; a deeper chain is damage.
    private const int MaxDepth = 8;

    // The objects between an Rx timer and the program's delegate, or between a PeriodicTimer and the call that awaits it.
    private const int MaxLinks = 64;

    // The calls that wait for one another.
    private const int MaxCalls = 256;

    private const string Rx = "System.Reactive.";

    private const string DelayPromise = "System.Threading.Tasks.Task+DelayPromise";
    private const string DelayPromiseWithCancellation = "System.Threading.Tasks.Task+DelayPromiseWithCancellation";

    private readonly RuleContext _context;
    private readonly HeapGraph _heap;
    private readonly HeapDominators _dominators;
    private readonly ReferenceGraph _graph;
    private readonly AsyncRoles _roles;
    private readonly RepeatingCode? _code;
    private readonly TimedCallList _repeated = new([], []);
    private readonly TimedCallList _undecided = new([], []);
    private readonly List<AbandonedRequest> _abandoned = [];
    private readonly HashSet<ulong> _abandonedNotChecked = [];

    private TimedCalls(RuleContext context, AsyncRoles roles)
    {
        _context = context;
        _heap = context.Heap;
        _dominators = context.Dominators;
        _graph = _dominators.Graph;
        _roles = roles;
        _code = context.Session is { } session ? new RepeatingCode(session, context.Runtime) : null;
    }

    /// <summary>Reads what the timers call.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="queues">The timers of the runtime.</param>
    /// <param name="roles">What the heap's objects have to do with async calls.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    public static TimedCallsFound Find(RuleContext context, TimerQueues queues, AsyncRoles roles, CancellationToken cancellationToken)
    {
        var calls = new TimedCalls(context, roles);
        int timers = 0;
        Dictionary<ulong, ClrObject> holders = ClrTimers.Holders(context.Instances);
        foreach (ActiveTimer timer in queues.Timers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (timer.IsPeriodic)
            {
                timers += calls.Add(timer, holders) ? 1 : 0;
            }
            else
            {
                calls.AddRepeated(timer, holders);
            }
        }

        timers += calls.AddDispatcherTimers(cancellationToken) + calls.AddFormsTimers(cancellationToken);
        return new TimedCallsFound(calls._repeated, calls._undecided, calls._code?.Missing ?? [], timers, calls._abandoned, calls._abandonedNotChecked.Count);
    }

    /// <inheritdoc cref="TimedCall.MethodOn"/>
    public static string? MethodOn(ClrObject @delegate, ulong subscriber, int depth)
    {
        if (depth < MaxDepth && ClrDelegates.Target(@delegate) is { Type: { } type } target)
        {
            if (ClrDelegates.IsDelegate(type))
            {
                return MethodOn(target, subscriber, depth + 1);
            }

            if (ClrClosures.IsClosure(type) && target.Address != subscriber)
            {
                foreach (ClrInstanceField field in type.Fields)
                {
                    if (field.IsObjectReference && field.ReadObject(target.Address, interior: false) is { IsValid: true, Type: { } captured } wrapped &&
                        ClrDelegates.IsDelegate(captured) && Leads(wrapped, subscriber))
                    {
                        return MethodOn(wrapped, subscriber, depth + 1);
                    }
                }
            }
        }

        return NameOf(@delegate);
    }

    // Whether a delegate runs on the object, or on a lambda's object that captured it or a delegate that does.
    private static bool Leads(ClrObject @delegate, ulong subscriber, int depth = 0) =>
        depth < MaxDepth && ClrDelegates.Target(@delegate) is { Type: { } type } target &&
        (target.Address == subscriber ||
            (ClrDelegates.IsDelegate(type) && Leads(target, subscriber, depth + 1)) ||
            (ClrClosures.IsClosure(type) && type.Fields.Any(f => f.IsObjectReference && f.ReadObject(target.Address, interior: false) is { IsValid: true, Type: { } captured } held &&
                (held.Address == subscriber || (ClrDelegates.IsDelegate(captured) && Leads(held, subscriber, depth + 1))))));

    private static string? NameOf(ClrObject @delegate) =>
        ClrDelegates.Method(@delegate) is { } method ? Subject.Method(ClrMapping.MethodName(method)).Id
            : ClrDelegates.TypeOfLostMethod(@delegate) is { } type ? $"{type.DisplayName ?? "?"}.?"
            : null;

    // Whether the timer runs until something stops it, so that what it calls was looked at.
    private bool Add(ActiveTimer timer, Dictionary<ulong, ClrObject> holders)
    {
        int list = _graph.NodeOf(timer.Timer.Address);
        int callback = _graph.NodeOf(timer.Callback.Address);
        if (list < 0 || callback < 0)
        {
            return false;
        }

        if (ClrTimers.TimersTimerOf(timer) is { } timersTimer)
        {
            // Its callback leads to it, and it to what it calls, so the callback stands for each of its handlers.
            foreach (ClrObject handler in ClrTimers.ElapsedHandlers(timersTimer))
            {
                AddDelegate(_repeated, list, callback, handler, state: default, [_graph.NodeOf(timersTimer.Address)], timer.QueueObject.Address);
            }

            return true;
        }

        if (timer.State.Type?.DisplayName == ClrTimers.PeriodicTimerState)
        {
            AddLoop(list, timer.State, TimedCallKind.Loop, timer.QueueObject.Address);
            return true;
        }

        int[] endedBy = [];
        if (holders.TryGetValue(timer.Timer.Address, out ClrObject holder))
        {
            if (_heap.IsLive(holder.Address))
            {
                endedBy = [_graph.NodeOf(holder.Address)];
            }
            else if (holder.Type!.DisplayName == "System.Threading.Timer")
            {
                return false;
            }
        }

        AddDelegate(_repeated, list, callback, timer.Callback, timer.State, endedBy, timer.QueueObject.Address);
        return true;
    }

    // A timer that fires once, when what runs then starts it again, or waits for the next one in a loop.
    private void AddRepeated(ActiveTimer timer, Dictionary<ulong, ClrObject> holders)
    {
        int list = _graph.NodeOf(timer.Timer.Address);
        int callback = _graph.NodeOf(timer.Callback.Address);
        if (_code is null || list < 0 || callback < 0)
        {
            return;
        }

        if (timer.State.Type?.DisplayName is DelayPromise or DelayPromiseWithCancellation)
        {
            AddLoop(list, timer.State, TimedCallKind.DelayLoop, timer.QueueObject.Address);
        }
        else if (ClrTimers.TimersTimerOf(timer) is { } timersTimer)
        {
            foreach (ClrObject handler in ClrTimers.ElapsedHandlers(timersTimer))
            {
                if (ListFor(StartsAgain(handler, state: default, timersTimer.Address)) is { } calls)
                {
                    AddDelegate(calls, list, callback, handler, state: default, [_graph.NodeOf(timersTimer.Address)], timer.QueueObject.Address, TimedCallKind.StartedAgain);
                }
            }
        }
        else if (holders.TryGetValue(timer.Timer.Address, out ClrObject holder) && _heap.IsLive(holder.Address) &&
            ListFor(StartsAgain(timer.Callback, timer.State, holder.Address)) is { } calls)
        {
            AddDelegate(calls, list, callback, timer.Callback, timer.State, [_graph.NodeOf(holder.Address)], timer.QueueObject.Address, TimedCallKind.StartedAgain);
        }
    }

    private TimedCallList? ListFor(bool? repeats) => repeats switch
    {
        true => _repeated,
        null => _undecided,
        false => null,
    };

    private bool? StartsAgain(ClrObject @delegate, ClrObject state, ulong timer)
    {
        if (ClrDelegates.Method(@delegate) is not { } method || !ClrTasks.IsProgramMethod(ClrMapping.MethodName(method)))
        {
            return false;
        }

        // The method finds its timer in a field of its object, or of one that its lambda captured.
        HashSet<string> fields = new(StringComparer.Ordinal);
        foreach (ClrObject start in new[] { ClrDelegates.Target(@delegate) ?? default, state })
        {
            AddFieldsWith(start, timer, fields, depth: 0);
        }

        return _code!.StartsAgain(method, fields);
    }

    private static void AddFieldsWith(ClrObject obj, ulong timer, HashSet<string> fields, int depth)
    {
        if (obj is not { IsValid: true, Type: { } type } || !ClrTasks.IsProgramMethod(type.DisplayName ?? ""))
        {
            return;
        }

        foreach (ClrInstanceField field in type.Fields.Where(static f => f is { IsObjectReference: true, Name: not null }))
        {
            ClrObject value = field.ReadObject(obj.Address, interior: false);
            if (value.Address == timer)
            {
                fields.Add(field.Name!);
            }
            else if (depth == 0 && ClrClosures.IsClosure(type))
            {
                AddFieldsWith(value, timer, fields, depth + 1);
            }
        }
    }

    // A static method, and a lambda that captures nothing, which runs on a cached instance of its compiler-generated class,
    // work on the state that the timer passes them.
    private void AddDelegate(TimedCallList calls, int list, int item, ClrObject @delegate, ClrObject state, int[] endedBy, ulong queue, TimedCallKind kind = TimedCallKind.Periodic)
    {
        ClrObject? target = ClrDelegates.Target(@delegate);
        if (target is { Type: { DisplayName: { } name } targetType } && !ClrClosures.IsShared(targetType))
        {
            if (name.StartsWith(Rx, StringComparison.Ordinal))
            {
                AddThroughRx(calls, list, item, _graph.NodeOf(target.Value.Address), endedBy, queue);
            }
            else
            {
                calls.Calls.Add(new TimedCall(new ListedHandler(list, item, @delegate, WitnessOf(_graph.NodeOf(@delegate.Address), item), endedBy), Method: null, kind, queue));
            }
        }
        else if (state is { IsValid: true, Type: { DisplayName: { } stateName } stateType } && _graph.NodeOf(state.Address) is >= 0 and var stateNode)
        {
            if (stateName.StartsWith(Rx, StringComparison.Ordinal))
            {
                AddThroughRx(calls, list, stateNode, stateNode, endedBy, queue);
            }
            else
            {
                string? method = ClrDelegates.IsDelegate(stateType) ? null : NameOf(@delegate);
                calls.Calls.Add(new TimedCall(new ListedHandler(list, stateNode, state, stateNode, endedBy), method, kind, queue));
            }
        }
    }

    // The program's delegates that a timer of Rx leads to through the operators of its query. An operator that something
    // else references too is part of another query as well.
    private void AddThroughRx(TimedCallList calls, int list, int item, int start, int[] endedBy, ulong queue)
    {
        if (start < 0)
        {
            return;
        }

        List<(int Node, int Witness)> links = [(start, start)];
        HashSet<int> seen = [start];
        for (int next = 0; next < links.Count && links.Count <= MaxLinks; next++)
        {
            (int node, int witness) = links[next];
            foreach (int child in _graph.Graph.Successors(node))
            {
                if (_graph.Type(child) is not { DisplayName: { } name } type ||
                    !(_dominators.Index.IsDeadEnd(child) || (_dominators.Index.KeptNumber(child) >= 0 && seen.Contains(_dominators.Index.Dominator(child)))) ||
                    !seen.Add(child))
                {
                    continue;
                }

                int childWitness = WitnessOf(child, witness);
                if (!ClrDelegates.IsDelegate(type))
                {
                    if (name.StartsWith(Rx, StringComparison.Ordinal))
                    {
                        links.Add((child, childWitness));
                    }
                }
                else if (_heap.GetObject(_graph.Address(child)) is var @delegate && ClrDelegates.Target(@delegate) is { Type: { DisplayName: { } targetName } targetType })
                {
                    if (targetName.StartsWith(Rx, StringComparison.Ordinal))
                    {
                        links.Add((child, childWitness));
                    }
                    else if (ClrTasks.IsProgramMethod(targetName) && !ClrClosures.IsShared(targetType))
                    {
                        calls.Calls.Add(new TimedCall(new ListedHandler(list, item, @delegate, childWitness, endedBy), Method: null, TimedCallKind.Periodic, queue));
                    }
                }
            }
        }
    }

    // The async method that awaits a PeriodicTimer, or a delay in a loop, when nothing waits for its call: one that something does is part of that.
    private void AddLoop(int list, ClrObject state, TimedCallKind kind, ulong queue)
    {
        if (_graph.NodeOf(state.Address) is not (>= 0 and var item) || CallAwaiting(item) is not { } call)
        {
            return;
        }

        List<int> endedBy = state.TryReadObjectField("_owner", out ClrObject periodicTimer) && _graph.NodeOf(periodicTimer.Address) is >= 0 and var owner ? [owner] : [];
        (ClrObject[] Objects, ClrObject Call, string Method)? outermost = null;
        bool? loops = kind == TimedCallKind.Loop;
        (ClrObject Call, string Method)? looping = null;
        bool notTold = false;
        for (int i = 0; i < MaxCalls; i++)
        {
            endedBy.Add(_graph.NodeOf(call.Address));
            if (call.Type is not { DisplayName: { } name })
            {
                return;
            }

            if (ClrTasks.AsyncMethod(name) is { } method)
            {
                bool isOfProgram = ClrTasks.IsProgramMethod(method);
                outermost = isOfProgram && ObjectsOf(call) is { Length: > 0 } runsOn ? (runsOn, call, method) : null;
                loops = Loops(_code!.WaitsInLoop(call));
                looping ??= loops == true && isOfProgram ? (call, method) : null;

                // The web server awaits what serves a request, however the program came to it.
                if ((looping is not null || notTold) && ClrWebServer.RequestOf(call) is { } request)
                {
                    AddIfAbandoned(request);
                    return;
                }
            }
            else if (call.Type is { } type && ClrTasks.IsRuntimeAsyncTask(type))
            {
                // Such a call keeps each of its methods, without a name for what the method runs on.
                outermost = null;
                foreach (SuspendedMethod suspended in _context.RuntimeAsync.Of(call)?.Methods ?? [])
                {
                    loops = Loops(_code!.WaitsInLoop(suspended));
                    looping ??= loops == true && suspended is { IsAsync: true, Name: { } suspendedName } && ClrTasks.IsProgramMethod(suspendedName) ? (suspended.Continuation, suspendedName) : null;
                    if ((looping is not null || notTold) && ClrWebServer.RequestOf(suspended) is { } request)
                    {
                        AddIfAbandoned(request);
                        return;
                    }
                }
            }

            ClrObject[] waiting = [.. AsyncSnapshot.Continuations(call).Take(2)];
            if (waiting.Length == 0)
            {
                break;
            }

            if (waiting is not [var only])
            {
                return;
            }

            if (only.Type?.DisplayName == ClrTasks.RuntimeAsyncTaskContinuation && only.TryReadObjectField("RuntimeAsyncTask", out ClrObject resumed) && resumed.IsValid)
            {
                only = resumed;
            }

            if (only.Type is not { } waitingType || !ClrTasks.IsTask(waitingType) || _graph.NodeOf(only.Address) < 0)
            {
                return;
            }

            call = only;
        }

        if (outermost is { } loop && ListFor(loops != false && loop.Objects.Length > 1 ? _code?.NotKnown(loop.Call) : loops) is { } calls)
        {
            calls.Loops.UnionWith(endedBy);
            calls.Calls.AddRange(loop.Objects.Select(o => new TimedCall(new ListedHandler(list, item, o, WitnessOf(_graph.NodeOf(o.Address), item), endedBy), loop.Method, kind, queue)));
        }

        bool? Loops(bool? waitsInLoop)
        {
            notTold |= waitsInLoop is null;
            return loops == true ? true : loops | waitsInLoop;
        }

        void AddIfAbandoned(ClrObject request)
        {
            if (!ClrWebServer.HasClientGone(request))
            {
                return;
            }

            if (looping is { } endless)
            {
                _abandoned.Add(new AbandonedRequest(request, endless.Call, endless.Method, kind == TimedCallKind.DelayLoop));
            }
            else
            {
                _abandonedNotChecked.Add(request.Address);
            }
        }
    }

    private ClrObject? CallAwaiting(int signal)
    {
        List<int> links = [signal];
        HashSet<int> seen = [signal];
        for (int next = 0; next < links.Count; next++)
        {
            foreach (int child in _graph.Graph.Successors(links[next]))
            {
                if (!seen.Add(child))
                {
                    continue;
                }

                switch (_roles.Of(child))
                {
                    // A runtime-async call is its task, which what waits for the signal leads to: the other objects each keep one
                    // of its methods.
                    case AsyncRole.Call when _graph.Type(child) is { } type && !ClrTasks.IsRuntimeAsyncContinuation(type):
                        return _heap.GetObject(_graph.Address(child));
                    case AsyncRole.Call or AsyncRole.Link when links.Count < MaxLinks && (_roles.Of(child) == AsyncRole.Link || _graph.Type(child)?.DisplayName == ClrTasks.RuntimeAsyncTaskContinuation):
                        links.Add(child);
                        break;
                }
            }
        }

        return null;
    }

    // The object whose method an async call runs, or for a static method the one object of the program that it uses. All that
    // it uses when neither the dump nor this machine has the names that would tell: one of them is it.
    private static ClrObject[] ObjectsOf(ClrObject call)
    {
        if (ClrTasks.StateMachineIn(call) is not { } machine)
        {
            return [];
        }

        if (machine.Type.GetFieldByName(ClrClosures.This) is { IsObjectReference: true } self)
        {
            return self.ReadObject(machine.Address, machine.Interior) is { IsValid: true, Type: not null } runsOn ? [runsOn] : [];
        }

        ClrObject[] used =
        [
            .. machine.Type.Fields.Where(static f => f.IsObjectReference)
                .Select(f => f.ReadObject(machine.Address, machine.Interior))
                .Where(static o => o is { IsValid: true, Type.DisplayName: { } name } && ClrTasks.IsProgramMethod(name) && !ClrDelegates.IsDelegate(o.Type))
                .DistinctBy(static o => o.Address),
        ];
        return used.Length == 1 || MetadataNames.MissingFileOf(machine.Type) is not null ? used : [];
    }

    // The timers of WPF and Avalonia: a list of their dispatcher holds each that runs, and its Tick event what it calls.
    private int AddDispatcherTimers(CancellationToken cancellationToken)
    {
        int timers = 0;
        foreach (int dispatcher in OfType(static name => name.EndsWith(".Threading.Dispatcher", StringComparison.Ordinal), cancellationToken))
        {
            if (!_heap.GetObject(_graph.Address(dispatcher)).TryReadObjectField("_timers", out ClrObject running) || !running.IsValid ||
                !running.TryReadObjectField("_items", out ClrObject items) || _graph.NodeOf(items.Address) is not (>= 0 and var list))
            {
                continue;
            }

            foreach (int item in _graph.Graph.Successors(list))
            {
                timers++;
                AddUiTimer(list, item, item, "Tick", running.Address);
                if (_heap.GetObject(_graph.Address(item)).TryReadObjectField("_operation", out ClrObject queued) && _graph.NodeOf(queued.Address) is >= 0 and var operation)
                {
                    // A timer waits in the dispatcher's queue for its turn, in WPF from its start on, and what is queued has
                    // the timer as its argument, or calls it.
                    foreach (int callback in _graph.Graph.Successors(operation))
                    {
                        if (callback == item || (ClrDelegates.IsDelegate(_graph.Type(callback)!) && ClrDelegates.Target(_heap.GetObject(_graph.Address(callback)))?.Address == _graph.Address(item)))
                        {
                            AddUiTimer(operation, callback, item, "Tick", running.Address);
                        }
                    }
                }
            }
        }

        return timers;
    }

    // A timer of Windows Forms has a handle to itself while it runs.
    private int AddFormsTimers(CancellationToken cancellationToken)
    {
        int timers = 0;
        for (int root = ReferenceGraph.VirtualRoot + 1; root < _graph.FirstObject; root++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_graph.Root(root) is { Kind: RootKind.Handle } && _graph.Graph.Successors(root) is [var item] && _graph.Type(item)?.DisplayName == "System.Windows.Forms.Timer")
            {
                timers++;
                AddUiTimer(root, item, item, "_onTimer", _graph.Address(item));
            }
        }

        return timers;
    }

    private void AddUiTimer(int list, int item, int timer, string field, ulong queue)
    {
        if (_heap.GetObject(_graph.Address(timer)).TryReadObjectField(field, out ClrObject tick) && tick is { IsValid: true, Type: { } type } && ClrDelegates.Layout(type) is { } layout)
        {
            foreach (ClrObject handler in ClrDelegates.Invocations(tick, layout))
            {
                AddDelegate(_repeated, list, item, handler, state: default, [timer], queue);
            }
        }
    }

    private IEnumerable<int> OfType(Func<string, bool> named, CancellationToken cancellationToken)
    {
        HashSet<int> types = [.. Enumerable.Range(0, _graph.Types.Count).Where(i => _graph.Types[i].DisplayName is { } name && named(name))];
        if (types.Count == 0)
        {
            yield break;
        }

        for (int node = _graph.FirstObject; node < _graph.NodeCount; node++)
        {
            if ((node & 0xFFFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (types.Contains(_graph.TypeNumber(node)))
            {
                yield return node;
            }
        }
    }

    // An object with a single referrer is in use when that referrer is.
    private int WitnessOf(int node, int referrer) => node < 0 || _dominators.Index.IsDeadEnd(node) ? referrer : node;
}
