// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Diagnostics;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0010: async calls that wait for a task that nothing but hung calls can reach, so they wait forever.</summary>
/// <param name="maxWaitingObjects">
/// How many objects the waits of all tasks may hold together. Each task's wait is followed from the task, and the waits
/// of many tasks can share the calls above them, so this bounds the walk when they share a large tree of calls.
/// </param>
internal sealed class AsyncHangRule(int maxWaitingObjects = AsyncHangRule.MaxWaitingObjects) : IRule
{
    private const int MaxWaitingObjects = 1_000_000;

    private readonly int _maxWaitingObjects = maxWaitingObjects >= 0 ? maxWaitingObjects : throw new ArgumentOutOfRangeException(nameof(maxWaitingObjects));

    private const int CancellationInterval = 4096;

    // How many roots to search from for the path to a hung call of a method: each search can visit a million objects.
    private const int MaxPathRoots = 2;

    private const string SemaphoreWait = "System.Threading.SemaphoreSlim+TaskNode";

    // What holds the continuations of a task that has more than one.
    private const string ContinuationList = "System.Collections.Generic.List<System.Object>";
    private const string ObjectArray = "System.Object[]";

    private static readonly CompositeFormat CompletionSourceCalls =
        CompositeFormat.Parse("{0} of {1} wait forever: each awaits the task of a TaskCompletionSource that nothing but hung calls can reach.");

    private static readonly CompositeFormat CompletionSourceCall =
        CompositeFormat.Parse("{0} of {1} waits forever: it awaits the task of a TaskCompletionSource that nothing but hung calls can reach.");

    private static readonly CompositeFormat SemaphoreCalls =
        CompositeFormat.Parse("{0} of {1} wait forever: each awaits a SemaphoreSlim that nothing but hung calls can reach.");

    private static readonly CompositeFormat SemaphoreCall =
        CompositeFormat.Parse("{0} of {1} waits forever: it awaits a SemaphoreSlim that nothing but hung calls can reach.");

    private static readonly CompositeFormat NeverStartedCalls =
        CompositeFormat.Parse("{0} of {1} wait forever: each awaits a task that was never started, which nothing but hung calls can reach.");

    private static readonly CompositeFormat NeverStartedCall =
        CompositeFormat.Parse("{0} of {1} waits forever: it awaits a task that was never started, which nothing but hung calls can reach.");

    private static readonly CompositeFormat StaticSourceCalls =
        CompositeFormat.Parse("{0} of {1} may wait forever: each awaits the task of a TaskCompletionSource that only static fields of the program can reach, such as {2}.");

    private static readonly CompositeFormat StaticSourceCall =
        CompositeFormat.Parse("{0} of {1} may wait forever: it awaits the task of a TaskCompletionSource that only static fields of the program can reach, such as {2}.");

    private static readonly CompositeFormat UnnamedStaticSourceCalls =
        CompositeFormat.Parse("{0} of {1} may wait forever: each awaits the task of a TaskCompletionSource that only static fields of the program can reach.");

    private static readonly CompositeFormat UnnamedStaticSourceCall =
        CompositeFormat.Parse("{0} of {1} may wait forever: it awaits the task of a TaskCompletionSource that only static fields of the program can reach.");

    /// <summary>
    /// How many calls of the program must await one completion source that only the program's static fields can reach
    /// before the rule reports them: a few calls that wait for a signal, such as for the program to stop, are common.
    /// </summary>
    internal const int MinCallsOnStaticSource = 10;

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0010",
        Title = "Async hang",
        Problem = "async-hang",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports async methods of the program whose calls wait forever: each awaits, directly or through the "
            + "calls it awaits, a task that nothing but hung calls can reach, so no code can complete it. Such a task is "
            + "the task of a TaskCompletionSource, or a SemaphoreSlim wait, that was dropped or that only hung calls "
            + "hold, as when a table of pending calls forgets a call without completing it; or a task that was created "
            + "but never started. Code that can still run, through a root, a weak or dependent handle, or an object that "
            + "waits for its finalizer, and calls whose wait can end, may complete such a task, so their waits are not "
            + "reported. Only calls that are still referenced count. Task.WhenAny, WaitAsync and a cancellation token end "
            + "a wait on their own, and Task.Delay(Timeout.Infinite) waits forever by design, so these are not reported. "
            + $"When {MinCallsOnStaticSource} or more calls await one TaskCompletionSource that only static fields of the "
            + "program can reach, and no thread that can run again, handle, timer or call that can resume references it, "
            + "they are reported "
            + "with low confidence: they wait forever unless code reads such a field and completes it, which a dump cannot "
            + $"show. One finding per method and kind of task it waits for, at most {MaxFindings} findings.",
        MessageFormat = CompletionSourceCalls,
        OtherMessageFormats =
        [
            CompletionSourceCall, SemaphoreCalls, SemaphoreCall, NeverStartedCalls, NeverStartedCall,
            StaticSourceCalls, StaticSourceCall, UnnamedStaticSourceCalls, UnnamedStaticSourceCall,
        ],
    };

    private enum WaitKind
    {
        CompletionSource,
        Semaphore,
        NeverStarted,
    }

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.Runtime.ClrInfo.Flavor == ClrFlavor.Desktop)
        {
            return new NotApplicable(".NET Framework resumes async methods through MoveNextRunner objects, which this rule does not follow, so an async hang is not ruled out.");
        }

        // A completion source referenced from memory the dump lacks would look unreferenced.
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        List<PendingWait> waits = [];
        int runtimeAsync = 0;
        int pastLimit = 0;
        int budget = _maxWaitingObjects;
        foreach (ClrObject task in context.Instances.Of(InstanceKind.Task))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!heap.IsLive(task.Address) || LeafKind(task) is not { } kind)
            {
                continue;
            }

            if (Chain(task, ref budget, cancellationToken) is not { } chain)
            {
                pastLimit++;
            }
            else if (chain.Calls.Count > 0)
            {
                waits.Add(new PendingWait(task, kind, chain));
            }
            else if (chain.RuntimeAsync)
            {
                runtimeAsync++;
            }
        }

        // Calls that runtime async runs have no state machine to name, and a wait that is not followed whole could
        // look like one that something else can end.
        string[] notFollowedIds = NotFollowed(context, runtimeAsync, pastLimit, out string notFollowed);
        if (waits.Count == 0)
        {
            string machines = pastLimit > 0 ? "No async state machine that the rule followed" : "No async state machine of the program";
            return new RuledOut($"{machines} awaits a task that waits for its completion source, a semaphore or to be started.{notFollowed}")
            {
                EvidenceIds = notFollowedIds,
            };
        }

        Marking marking = WaitsThatCanEnd(context.Runtime, heap, waits, skipRoot: null, cancellationToken);
        List<WaitGroup> groups = Groups(marking.Hung);
        List<SleepCheck> sleeps = [];
        List<WaitGroup> staticGroups = groups.Count < MaxFindings ? Groups(OnlyStaticFieldsReach(context, heap, waits, marking, sleeps, cancellationToken)) : [];
        if (groups.Count == 0 && staticGroups.Count == 0)
        {
            string[] notCheckedIds = SleepsNotChecked(context, sleeps, out string notChecked);
            return new RuledOut((waits.Count == 1
                ? "1 task that an async state machine of the program awaits can still be completed: something that does not wait for it can reach it."
                : $"{Count(waits.Count)} tasks that async state machines of the program await can still be completed: something that does not wait for them can reach them.") + notFollowed + notChecked)
            {
                EvidenceIds = [.. notFollowedIds, .. notCheckedIds],
            };
        }

        string[] caveatIds = [.. StackGapEvidence(context, heap), .. notFollowedIds];
        string[] sleepIds = staticGroups.Count > 0 ? [.. SleepsReadOutsideTheDump(context, sleeps), .. SleepsNotChecked(context, sleeps, out _)] : [];
        Confidence confidence = GivenStackGaps(Confidence.High, heap.UnscannedThreads.Count);
        return new Detected(
        [
            .. groups.Select(g => Report(context, heap, marking, g.Method, g.Kind, g.Calls, caveatIds, confidence, cancellationToken)),
            .. staticGroups.Take(MaxFindings - groups.Count).Select(g => ReportStaticSource(context, heap, marking, g.Method, g.Calls, [.. caveatIds, .. sleepIds], cancellationToken)),
        ]);
    }

    /// <summary>The calls of each method that wait, by the kind of task they wait for, the method with the most calls first, at most <see cref="MaxFindings"/>.</summary>
    private static List<WaitGroup> Groups(IEnumerable<PendingWait> waits) =>
        [
            .. waits
                .SelectMany(static w => w.Chain.Calls.Select(call => (Call: call, Wait: w)))
                .GroupBy(static c => (c.Call.Method, c.Wait.Kind))
                .Select(static g => new WaitGroup(g.Key.Method, g.Key.Kind, [.. g.DistinctBy(static c => c.Call.Address)]))
                .OrderByDescending(static g => g.Calls.Count)
                .ThenBy(static g => g.Method, StringComparer.Ordinal)
                .Take(MaxFindings),
        ];

    /// <summary>
    /// The waits for a completion source that at least <see cref="MinCallsOnStaticSource"/> calls of the program await,
    /// and that code can still complete only through the program's own static fields: marked again without them as
    /// roots, and without the stacks of threads that run no code of the program, nothing reaches their tasks. A thread
    /// that runs code of the program, unless it sleeps for good, a handle, a timer, a work item, an event of .NET, such as
    /// <c>AppDomain.ProcessExit</c>, or a call that can resume, would reach them through a root of its own. Adds to
    /// <paramref name="sleeps"/> what the code of each thread in <c>Thread.Sleep</c> says about how long it sleeps.
    /// </summary>
    private static List<PendingWait> OnlyStaticFieldsReach(
        RuleContext context, HeapGraph heap, List<PendingWait> waits, Marking marking, List<SleepCheck> sleeps, CancellationToken cancellationToken)
    {
        HashSet<ulong> hung = [.. marking.Hung.Select(static w => w.Task.Address)];
        List<PendingWait> candidates =
        [
            .. waits.Where(w => w.Kind == WaitKind.CompletionSource && w.Chain.Calls.Count >= MinCallsOnStaticSource && !hung.Contains(w.Task.Address)),
        ];
        if (candidates.Count == 0)
        {
            return [];
        }

        // A thread that runs no code of the program, such as an idle thread-pool thread, cannot complete the source until
        // it is given work, which reaches it through a root of its own; a stale word on its stack would hide every call.
        // Nor can a thread that sleeps for good, whatever its frames hold, as a program's main thread does in
        // Thread.Sleep(Timeout.Infinite) under the frame that started the calls.
        HashSet<string> idleStacks =
        [
            .. context.Stacks.Groups
                .Where(static g => g.FrameCount == g.Frames.Count && !g.Frames.Any(static f => f.Kind == FrameKind.Managed && ClrTasks.IsProgramMethod(f.Name)))
                .SelectMany(static g => g.Threads)
                .Select(static t => HeapGraph.StackRootName(t.ManagedThreadId)),
        ];
        if (context.Session is { } session)
        {
            // Threads that one method made sleep share what its code says.
            Dictionary<ulong, SleepCheck?> byCaller = [];
            foreach (ThreadActivity activity in context.Stacks.Activities)
            {
                if (activity is not { Blocking: Blocking.Sleep, Caller: { } caller })
                {
                    continue;
                }

                if (!byCaller.TryGetValue(caller.MethodDesc, out SleepCheck? sleep))
                {
                    byCaller[caller.MethodDesc] = sleep = activity.CheckSleep(session);
                }

                if (sleep is not null)
                {
                    sleeps.Add(sleep with { ThreadId = activity.Thread.ManagedThreadId });
                    if (sleep.ForGood is true)
                    {
                        idleStacks.Add(HeapGraph.StackRootName(activity.Thread.ManagedThreadId));
                    }
                }
            }
        }

        HashSet<ulong> unreached = [.. WaitsThatCanEnd(context.Runtime, heap, waits, Skip, cancellationToken).Hung.Select(static w => w.Task.Address)];
        return [.. candidates.Where(w => unreached.Contains(w.Task.Address))];

        bool Skip(HeapRoot root) => root.Kind switch
        {
            RootKind.StaticField => ClrTasks.IsProgramMethod(root.Name),
            RootKind.Stack => idleStacks.Contains(root.Name),
            _ => false,
        };
    }

    /// <summary>
    /// Threads counted as asleep for good on code read outside the dump, as evidence: the same dump can be read
    /// differently on a machine without that file.
    /// </summary>
    private static string[] SleepsReadOutsideTheDump(RuleContext context, List<SleepCheck> sleeps) =>
    [
        .. sleeps
            .Where(static s => s is { ForGood: true, FileSource: not null })
            .GroupBy(static s => (Method: ClrMapping.MethodName(s.Caller), File: FileName(s.Caller), Where: s.FileSource!.Value))
            .Select(g => context.AddEvidence(new CounterEvidence
            {
                Title = $"{Threads(g, "sleeps", "sleep")} for good in Thread.Sleep, as the code of {g.Key.Method} shows; the dump lacks that code, "
                    + $"so it was read from the same build of {g.Key.File} {Where(g.Key.Where)}",
                Name = "sleeps-read-outside-the-dump",
                Value = g.Count(),
                Unit = CounterUnit.Count,
            })),
    ];

    /// <summary>Threads in <c>Thread.Sleep</c> whose code neither the dump nor this machine has, as a sentence for a message and as evidence.</summary>
    private static string[] SleepsNotChecked(RuleContext context, List<SleepCheck> sleeps, out string sentence)
    {
        List<SleepCheck> notChecked = [.. sleeps.Where(static s => s.ForGood is null)];
        sentence = notChecked.Count == 0
            ? string.Empty
            : $" {Threads(notChecked, "is", "are")} in Thread.Sleep, and neither the dump nor this machine has the code that made {(notChecked.Count == 1 ? "it" : "them")} sleep, "
                + $"so whether {(notChecked.Count == 1 ? "it sleeps" : "they sleep")} for good was not checked.";
        return
        [
            .. notChecked
                .GroupBy(static s => (Method: ClrMapping.MethodName(s.Caller), File: FileName(s.Caller)))
                .Select(g => context.AddEvidence(new CounterEvidence
                {
                    Title = $"{Threads(g, "sleeps", "sleep")} in Thread.Sleep, but neither the dump nor this machine has the code of {g.Key.Method} in {g.Key.File}, "
                        + $"so whether {(g.Count() == 1 ? "it sleeps" : "they sleep")} for good was not checked, and {(g.Count() == 1 ? "its stack counts" : "their stacks count")} as code that can still complete a TaskCompletionSource",
                    Name = "sleeps-not-checked",
                    Value = g.Count(),
                    Unit = CounterUnit.Count,
                })),
        ];
    }

    private static string Threads(IEnumerable<SleepCheck> sleeps, string verb, string pluralVerb) => sleeps.ToList() switch
    {
        [var one] => $"Thread {one.ThreadId} {verb}",
        var many => $"{Count(many.Count)} threads {pluralVerb}",
    };

    private static string FileName(ClrMethod method) => Path.GetFileName(method.Type.Module.Name ?? method.Type.Module.AssemblyName) is { Length: > 0 } name ? name : "its module";

    private static string Where(ModuleFileSource source) => source switch
    {
        ModuleFileSource.LocalFile => "on this machine",
        ModuleFileSource.SymbolCache => "in the symbol cache",
        ModuleFileSource.SymbolServer => "from a symbol server",
        _ => "outside the dump",
    };

    /// <summary>The waits the rule did not follow, as a sentence for a message and as evidence.</summary>
    private string[] NotFollowed(RuleContext context, int runtimeAsync, int pastLimit, out string sentences)
    {
        List<string> ids = [];
        StringBuilder text = new();
        if (runtimeAsync > 0)
        {
            string tasks = runtimeAsync == 1 ? "1 task that only runtime-async calls await was" : $"{Count(runtimeAsync)} tasks that only runtime-async calls await were";
            text.Append($" {tasks} not followed.");
            ids.Add(context.AddEvidence(new CounterEvidence
            {
                Title = $"{tasks} not followed: runtime async leaves no state machine to name, so a hang of such calls is not reported",
                Name = "runtime-async-waits-not-followed",
                Value = runtimeAsync,
                Unit = CounterUnit.Count,
            }));
        }

        if (pastLimit > 0)
        {
            string tasks = pastLimit == 1 ? "1 task was" : $"{Count(pastLimit)} tasks were";
            string why = $"the rule follows at most {Count(_maxWaitingObjects)} objects that wait for tasks";
            text.Append($" {tasks} not followed: {why}.");
            ids.Add(context.AddEvidence(new CounterEvidence
            {
                Title = $"{tasks} not followed, so a hang of their calls is not reported: {why}",
                Name = "waits-past-the-limit",
                Value = pastLimit,
                Unit = CounterUnit.Count,
            }));
        }

        sentences = text.ToString();
        return [.. ids];
    }

    /// <summary>
    /// What a waiting task waits for, when only one party can end the wait: a promise made by a
    /// <c>TaskCompletionSource</c> (a plain <c>Task</c> or <c>Task&lt;T&gt;</c>), a <c>SemaphoreSlim</c> wait, or a task
    /// with code to run that was never started. Null for a completed task, a state machine, and a task that waits for
    /// other tasks, such as the promise of <c>Task.WhenAll</c>, or for a timer, such as <c>Task.Delay</c>'s.
    /// </summary>
    private static WaitKind? LeafKind(ClrObject task)
    {
        if (task.Type?.Name is not { } name || ClrTasks.State(task) is not { } state || (state & ClrTasks.Completed) != 0)
        {
            return null;
        }

        if ((state & ClrTasks.Promise) != 0)
        {
            return name == ClrTasks.TaskType || name.StartsWith($"{ClrTasks.TaskType}<", StringComparison.Ordinal) ? WaitKind.CompletionSource
                : name == SemaphoreWait ? WaitKind.Semaphore
                : null;
        }

        // A continuation is not started either, but waits for its antecedent.
        return (state & (ClrTasks.Started | ClrTasks.WaitingForActivation)) == 0 && task.TryReadObjectField("m_action", out ClrObject action) && action.IsValid
            ? WaitKind.NeverStarted
            : null;
    }

    /// <summary>
    /// The objects that cannot go on until <paramref name="task"/> completes, from its continuations up, without the task,
    /// and the calls of the program's async methods that await it, directly or through .NET's own calls: on each path up,
    /// the first. The walk stops at a task that can complete without the one it waits for, such as the promise of
    /// <c>Task.WhenAny</c>. Every object that waits counts: one left out could reach the task without waiting. A list of
    /// continuations holds them but does not wait itself: a task whose lists hold none, as when <c>Task.WhenAny</c>
    /// takes its continuation back, has nothing that waits. Null when the objects that wait, and a place for each slot
    /// of the lists read, would go past <paramref name="budget"/>; when something waits, they take that from it, else
    /// nothing. Past the budget, it is spent: the walk of a later task stops at its first object that waits, or list
    /// with slots to read.
    /// </summary>
    internal static WaitChain? Chain(ClrObject task, ref int budget, CancellationToken cancellationToken)
    {
        HashSet<ulong> objects = [task.Address];
        List<Call> calls = [];
        bool runtimeAsync = false;
        int containers = 0;
        long slots = 0;
        Queue<(ClrObject Object, bool Named)> pending = new([(task, false)]);
        long steps = 0;
        while (pending.TryDequeue(out (ClrObject Object, bool Named) current))
        {
            // A list is read whole or not at all.
            if (current.Object.IsArray && current.Object.AsArray().Length is > 0 and var length)
            {
                slots += length;
                if (Taken() > budget)
                {
                    return PastTheBudget(ref budget);
                }
            }

            foreach (ChainLink next in SynchronizationContexts.Resumes(current.Object, int.MaxValue))
            {
                if (++steps % CancellationInterval == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                ClrObject waiter = next.Object;
                if (waiter.Type is not { Name: { } name } type || (ClrTasks.IsTask(type) && SynchronizationContexts.CanCompleteWithoutItsAntecedent(waiter)) ||
                    !objects.Add(waiter.Address))
                {
                    continue;
                }

                bool named = current.Named;
                if (name is ContinuationList or ObjectArray)
                {
                    containers++;
                }
                else
                {
                    runtimeAsync |= ClrTasks.IsRuntimeAsync(type);
                    if (ClrTasks.AsyncMethod(name) is { } method)
                    {
                        // An async iterator's state machine, and any in a debug build, is a class: an object of its own.
                        ulong stateMachine = waiter.TryReadObjectField("StateMachine", out ClrObject machine) && machine.IsValid ? machine.Address : 0;
                        if (stateMachine != 0)
                        {
                            objects.Add(stateMachine);
                        }

                        if (!named && ClrTasks.IsProgramMethod(method))
                        {
                            calls.Add(new Call(method, waiter.Address, stateMachine));
                            named = true;
                        }
                    }

                    if (Taken() > budget)
                    {
                        return PastTheBudget(ref budget);
                    }
                }

                pending.Enqueue((waiter, named));
            }
        }

        if (objects.Count - 1 == containers)
        {
            return new WaitChain([], [], RuntimeAsync: false);
        }

        budget -= (int)Taken();
        objects.Remove(task.Address);
        return new WaitChain(objects, calls, runtimeAsync);

        long Taken() => objects.Count - 1 - containers + slots;

        static WaitChain? PastTheBudget(ref int budget)
        {
            budget = 0;
            return null;
        }
    }

    /// <summary>
    /// Which waits can end: those whose task code that can still run reaches. That code starts at the roots, the targets
    /// of weak and dependent handles (whoever holds a weak reference or a <c>ConditionalWeakTable</c> can read them),
    /// and dead objects that wait for their finalizers, and goes on through every reference except those of the calls
    /// that wait. Once a wait's task is reached, its calls can resume, so their references are followed too, which can
    /// reach the tasks of other waits. A task that is never reached, nothing but hung calls can reach. Also records the
    /// root the marking first reached each waiting call, and each task, from. With <paramref name="skipRoot"/>, the roots it
    /// picks are left out, and the runtime's storage for static fields does not lead to the fields, which are roots of
    /// their own.
    /// </summary>
    private static Marking WaitsThatCanEnd(
        ClrRuntime runtime, HeapGraph heap, List<PendingWait> waits, Func<HeapRoot, bool>? skipRoot, CancellationToken cancellationToken)
    {
        Dictionary<ulong, PendingWait> open = [];
        HashSet<ulong> waiters = [];
        foreach (PendingWait wait in waits)
        {
            open.Add(wait.Task.Address, wait);
            waiters.UnionWith(wait.Chain.Objects);
        }

        // One bit per live object, by its number in the heap graph's marking, and the dead objects reached, from weak and
        // dependent handles and from objects that wait for their finalizers, by address, in bits allocated for the
        // segments they are in.
        ObjectMarks live = heap.Marks;
        live.BuildIndex();
        BitArray reached = new(live.ReachedCount);
        ObjectMarks? dead = null;

        Dictionary<ulong, HeapRoot> reachedFrom = [];
        Dictionary<ulong, HeapRoot> tasksReachedFrom = [];
        HashSet<ulong> parked = [];
        Stack<HeapGraph.ReferenceCursor> pending = [];
        long steps = 0;
        HeapRoot? from = null;

        foreach (HeapRoot root in heap.RootReferences)
        {
            if (skipRoot?.Invoke(root) == true)
            {
                continue;
            }

            from = root;
            Visit(root.Object);
            Drain();
            if (open.Count == 0)
            {
                return Done();
            }
        }

        from = null;
        foreach (ClrHandle handle in runtime.EnumerateHandles().Where(static h => !h.IsStrong))
        {
            Step();
            Visit(handle.Object.Address);
            Visit(handle.Dependent.Address);
        }

        // An object whose finalizer was suppressed, as Dispose does, stays registered until the next collection, but no
        // code of it runs again.
        foreach (ClrObject finalizable in runtime.Heap.EnumerateFinalizableObjects())
        {
            Step();
            if (!heap.IsLive(finalizable.Address) && finalizable.Type?.IsFinalizeSuppressed(finalizable.Address) == false)
            {
                Visit(finalizable.Address);
            }
        }

        Drain();
        return Done();

        Marking Done() => new([.. open.Values], reachedFrom, tasksReachedFrom);

        void Step()
        {
            if (++steps % CancellationInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        void Drain()
        {
            while (open.Count > 0 && pending.TryPop(out HeapGraph.ReferenceCursor cursor))
            {
                Step();

                // A chunk at a time, so a large array does not flood the stack: the rest waits under the chunk's objects.
                ReadOnlySpan<ulong> references = heap.NextReferences(ref cursor, withoutStaticFields: skipRoot is not null);
                if (!cursor.IsDone)
                {
                    pending.Push(cursor);
                }

                foreach (ulong reference in references)
                {
                    Visit(reference);
                }
            }
        }

        void Visit(ulong address)
        {
            if (address == 0 || !Mark(address))
            {
                return;
            }

            // A call that waits runs no code until its wait ends.
            if (waiters.Contains(address))
            {
                parked.Add(address);
                if (from is not null)
                {
                    reachedFrom.TryAdd(address, from);
                }

                return;
            }

            pending.Push(HeapGraph.ReferenceCursor.Before(address));
            if (open.Remove(address, out PendingWait? wait))
            {
                if (from is not null)
                {
                    tasksReachedFrom.TryAdd(address, from);
                }

                foreach (ulong waiter in wait.Chain.Objects)
                {
                    if (waiters.Remove(waiter) && parked.Remove(waiter))
                    {
                        pending.Push(HeapGraph.ReferenceCursor.Before(waiter));
                    }
                }
            }
        }

        // Whether the object is reached for the first time. The index also numbers an address that only shares a live
        // object's slot, so the object must start there. A reference read from a dead object is followed only to an
        // object that is still there.
        bool Mark(ulong address)
        {
            if (heap.IsLive(address) && live.IndexOf(address) is >= 0 and var index)
            {
                if (reached[index])
                {
                    return false;
                }

                reached[index] = true;
                return true;
            }

            dead ??= new ObjectMarks(runtime.Heap.Segments.Select(static s => s.ObjectRange), runtime.DataTarget.DataReader.PointerSize);
            return runtime.Heap.GetObject(address).IsValid && dead.AddReference(address) == Reach.First;
        }
    }

    private static Finding Report(
        RuleContext context,
        HeapGraph heap,
        Marking marking,
        string method,
        WaitKind kind,
        List<(Call Call, PendingWait Wait)> calls,
        string[] caveatIds,
        Confidence confidence,
        CancellationToken cancellationToken)
    {
        bool one = calls.Count == 1;
        (string what, CompositeFormat format) = kind switch
        {
            WaitKind.CompletionSource => ("the task of a TaskCompletionSource that nothing but hung calls can reach", one ? CompletionSourceCall : CompletionSourceCalls),
            WaitKind.Semaphore => ("a SemaphoreSlim that nothing but hung calls can reach", one ? SemaphoreCall : SemaphoreCalls),
            WaitKind.NeverStarted => ("a task that was never started, which nothing but hung calls can reach", one ? NeverStartedCall : NeverStartedCalls),
            _ => throw new UnreachableException(),
        };
        string count = one ? "1 call" : $"{Count(calls.Count)} calls";
        string countId = context.AddEvidence(Calls(heap, method, calls, $"{count} of {method} that {(one ? "waits" : "wait")} forever for {what}"));
        string? pathId = PathToWait(heap, marking, calls, $"How a root reaches a hung call of {method} and the task it waits for", cancellationToken) is { } path
            ? context.AddEvidence(path)
            : null;

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            confidence,
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = method, EvidenceId = pathId ?? countId },
            ],
            subjects: [Subject.Method(method)],
            evidenceIds: [countId, .. new[] { pathId }.OfType<string>(), .. caveatIds],
            messageFormat: format,
            doubt: DoubtGivenStackGaps(null, heap.UnscannedThreads.Count));
    }

    /// <summary>
    /// The calls of <paramref name="method"/> that wait for completion sources that only static fields of the program can
    /// reach: with low confidence, since code that reads such a field can still complete the source. The evidence is the
    /// chain from the static field the marking reached one of the tasks from to that task.
    /// </summary>
    private static Finding ReportStaticSource(
        RuleContext context,
        HeapGraph heap,
        Marking marking,
        string method,
        List<(Call Call, PendingWait Wait)> calls,
        string[] caveatIds,
        CancellationToken cancellationToken)
    {
        bool one = calls.Count == 1;
        string count = one ? "1 call" : $"{Count(calls.Count)} calls";
        string countId = context.AddEvidence(Calls(
            heap, method, calls, $"{count} of {method} that {(one ? "awaits" : "await")} the task of a TaskCompletionSource that only static fields of the program can reach"));

        // The marking reached the task from a static field of the program, unless a call that such a field let resume led
        // to it from another root.
        (HeapRoot Root, ulong Task)? source = calls
            .Select(static c => c.Wait.Task.Address)
            .Distinct()
            .Select(task => marking.TasksReachedFrom.TryGetValue(task, out HeapRoot? root) ? (Root: root, Task: task) : ((HeapRoot Root, ulong Task)?)null)
            .FirstOrDefault(static s => s is { Root: { Kind: RootKind.StaticField } root } && ClrTasks.IsProgramMethod(root.Name));
        string? pathId = null;
        string? fieldName = null;
        if (source is { Root: var field, Task: var task })
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (heap.FindPath(field.Object, task) is { } path)
            {
                pathId = context.AddEvidence(heap.DescribePath(field, path, $"How the static field {field.Name} reaches the task that calls of {method} await"));
                fieldName = field.Name;
            }
        }

        CompositeFormat format = (fieldName is null, one) switch
        {
            (false, false) => StaticSourceCalls,
            (false, true) => StaticSourceCall,
            (true, false) => UnnamedStaticSourceCalls,
            (true, true) => UnnamedStaticSourceCall,
        };
        string doubt = fieldName is null
            ? "Code that reads a static field of the program can still complete the TaskCompletionSource, as for a gate that opens when startup ends; the dump cannot show whether any will."
            : $"Code that reads {fieldName} can still complete the TaskCompletionSource, as for a gate that opens when startup ends; the dump cannot show whether any will.";

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            Confidence.Low,
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = method, EvidenceId = countId },
                .. fieldName is null ? (MessageArgument[])[] : [new MessageArgument { Text = fieldName, EvidenceId = pathId }],
            ],
            subjects: [Subject.Method(method), .. fieldName is null ? (Subject[])[] : [Subject.Field(fieldName)]],
            evidenceIds: [countId, .. pathId is null ? (string[])[] : [pathId], .. caveatIds],
            messageFormat: format,
            doubt: DoubtGivenStackGaps(doubt, heap.UnscannedThreads.Count));
    }

    /// <summary>The calls of <paramref name="method"/> by address, each with the task it awaits, as evidence.</summary>
    private static AsyncCallsEvidence Calls(HeapGraph heap, string method, List<(Call Call, PendingWait Wait)> calls, string title) => new()
    {
        Title = title,
        Method = method,
        Count = calls.Count,
        Calls =
        [
            .. calls
                .OrderBy(static c => c.Call.Address)
                .Take(AsyncCallsEvidence.MaxCalls)
                .Select(c => new AsyncCall
                {
                    Call = new ObjectRef { Address = Hex.Address(c.Call.Address), Type = heap.TypeOf(c.Call.Address) },
                    Awaits = new ObjectRef { Address = Hex.Address(c.Wait.Task.Address), Type = c.Wait.Task.Type?.Name ?? HeapGraph.UnknownType },
                }),
        ],
    };

    /// <summary>
    /// A chain of references from a root through one of <paramref name="calls"/> to the task it waits for. It starts at
    /// the root the marking reached the call from, or its state machine, or else one of the objects that wait with it,
    /// and searches once from each such root for the nearest of the calls it reached. Null when the walk from the roots
    /// reached none of them, or when no search reaches a call, or from the call the task it waits for.
    /// </summary>
    private static ObjectPathEvidence? PathToWait(
        HeapGraph heap, Marking marking, List<(Call Call, PendingWait Wait)> calls, string title, CancellationToken cancellationToken)
    {
        // The calls, and their state machines, that each root reached, with the task each waits for. Calls that share a
        // wait share the objects that wait with them, so those are searched once per wait.
        Dictionary<HeapRoot, Dictionary<ulong, ulong>> byRoot = [];
        Dictionary<ulong, HeapRoot?> fromChain = [];
        foreach ((Call call, PendingWait wait) in calls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            HeapRoot? root = marking.ReachedFrom.GetValueOrDefault(call.Address) ?? marking.ReachedFrom.GetValueOrDefault(call.StateMachine);
            if (root is null && !fromChain.TryGetValue(wait.Task.Address, out root))
            {
                fromChain[wait.Task.Address] = root = wait.Chain.Objects.Select(o => marking.ReachedFrom.GetValueOrDefault(o)).FirstOrDefault(static r => r is not null);
            }

            if (root is null)
            {
                continue;
            }

            if (!byRoot.TryGetValue(root, out Dictionary<ulong, ulong>? targets))
            {
                if (byRoot.Count == MaxPathRoots)
                {
                    break;
                }

                byRoot[root] = targets = [];
            }

            targets.TryAdd(call.Address, wait.Task.Address);
            if (call.StateMachine != 0)
            {
                targets.TryAdd(call.StateMachine, wait.Task.Address);
            }
        }

        foreach ((HeapRoot root, Dictionary<ulong, ulong> targets) in byRoot)
        {
            if (heap.FindPath(root.Object, targets.Keys.ToHashSet()) is not { } toCall)
            {
                continue;
            }

            // A call that only its task's continuation references is reached through the task, so the path holds both.
            ulong task = targets[toCall[^1]];
            if (toCall.Contains(task))
            {
                return heap.DescribePath(root, toCall, title);
            }

            if (heap.FindPath(toCall[^1], task) is { } toTask)
            {
                return heap.DescribePath(root, [.. toCall, .. toTask.Skip(1)], title);
            }
        }

        return null;
    }

    /// <summary>A call of an async method: its box, and its state machine when that is an object of its own, else 0.</summary>
    internal readonly record struct Call(string Method, ulong Address, ulong StateMachine);

    /// <summary>
    /// What waits for a task: the objects that cannot go on until it completes, the calls of the program's async methods
    /// among them, and whether runtime async runs any of them.
    /// </summary>
    internal sealed record WaitChain(HashSet<ulong> Objects, List<Call> Calls, bool RuntimeAsync);

    /// <summary>A task that only one party can complete, what kind it is, and what waits for it.</summary>
    private sealed record PendingWait(ClrObject Task, WaitKind Kind, WaitChain Chain);

    /// <summary>
    /// The waits whose task nothing but hung calls can reach, the root the marking first reached each waiting object
    /// from, and the root it reached each other wait's task from.
    /// </summary>
    private sealed record Marking(List<PendingWait> Hung, Dictionary<ulong, HeapRoot> ReachedFrom, Dictionary<ulong, HeapRoot> TasksReachedFrom);

    /// <summary>The calls of one method that wait for one kind of task.</summary>
    private sealed record WaitGroup(string Method, WaitKind Kind, List<(Call Call, PendingWait Wait)> Calls);
}
