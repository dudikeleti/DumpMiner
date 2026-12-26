// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Code;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>What the search for applications that wait for themselves to start found.</summary>
/// <param name="Found">The waits.</param>
/// <param name="Undecided">The lifetimes of the hosts that a callback waits for whose code neither the dump nor this machine has.</param>
/// <param name="Missing">The program's files with that code.</param>
internal sealed record StartWaits(List<StartWait> Found, List<ClrObject> Undecided, IReadOnlyCollection<string> Missing)
{
    /// <summary>
    /// Of the tasks of a <c>TaskCompletionSource</c> that calls await, those that the start of such a host waits for: when
    /// the callback is what completes one, the application waits for itself.
    /// </summary>
    public List<ClrObject> NotChecked(RuleContext context, IEnumerable<ClrObject> tasks)
    {
        HashSet<ulong> found = [.. Found.Select(static w => w.Task.Address)];
        return Undecided.Count == 0 ? [] :
            [.. tasks.Where(t => !found.Contains(t.Address) && Undecided.Exists(l => StartWait.ToTheStart(context, t, l) is { Calls.Count: > 0 }))];
    }
}

/// <summary>
/// An application that waits for itself to start: a hosted service awaits <c>ApplicationStarted</c> in its
/// <c>StartAsync</c>, and the host signals that only once every <c>StartAsync</c> has returned. Found from the callbacks of
/// <c>ApplicationStarted</c> to the tasks that they complete, and from there up to the host's own start.
/// </summary>
/// <param name="Lifetime">The host's <c>IHostApplicationLifetime</c>.</param>
/// <param name="Task">The task that a callback of <c>ApplicationStarted</c> completes and a call awaits.</param>
/// <param name="Source">The <c>TaskCompletionSource</c> whose task it is; 0 for a task that the token itself ends, as <c>Task.Delay</c> makes.</param>
/// <param name="Calls">The calls of the program between the task and the host's start, the one that awaits the task first, each with what it awaits.</param>
/// <param name="Waiting">The objects that wait for the task, those calls among them.</param>
/// <param name="MayEnd">Whether the wait has a way to end that the dump shows, such as a time limit or another task of <c>Task.WhenAny</c>.</param>
internal sealed record StartWait(
    ClrObject Lifetime, ClrObject Task, ulong Source, IReadOnlyList<(AsyncHangRule.Call Call, ClrObject Awaited)> Calls, IReadOnlySet<ulong> Waiting, bool MayEnd)
{
    private const string Closure = "+<>c__DisplayClass";

    // Objects the walk from one task visits at most: a start has few calls above it.
    private const int MaxVisited = 100_000;

    public static readonly CompositeFormat Of =
        CompositeFormat.Parse("{0} keeps the application from starting: it waits in {1} for ApplicationStarted, which the host signals only once the call has returned.");

    public static readonly CompositeFormat Itself =
        CompositeFormat.Parse("{0} keeps the application from starting: it awaits ApplicationStarted, which the host signals only once the call has returned.");

    /// <summary>Looks for the waits for <c>ApplicationStarted</c> that the start of the same host waits for.</summary>
    public static StartWaits Find(RuleContext context, CancellationToken cancellationToken)
    {
        List<StartWait> waits = [];
        List<ClrObject> undecided = [];
        SortedSet<string> missing = new(StringComparer.OrdinalIgnoreCase);
        CompletedSources? completed = null;
        foreach (ClrObject lifetime in context.Instances.Of(InstanceKind.HostLifetime).Where(l => context.Heap.IsLive(l.Address)))
        {
            HashSet<ulong> seen = [];
            foreach ((ClrObject callback, ClrObject state, bool linked) in ClrHosts.StartedSource(lifetime) is { } source ? ClrHosts.Callbacks(source) : [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool ofToken = state.IsValid && state.Type is { } type && ClrTasks.IsTask(type);
                foreach ((ClrObject task, ulong of) in ofToken ? [(state, 0UL)] : CompletedBy(lifetime, callback, state))
                {
                    if (seen.Add(task.Address) && ClrTasks.State(task) is { } flags && (flags & ClrTasks.Completed) == 0 && ToTheStart(context, task, lifetime) is ({ Count: > 0 } calls, var waiting, var another))
                    {
                        // Task.Delay with a time to wait has a timer.
                        bool timed = ofToken && !(task.TryReadObjectField("_timer", out ClrObject timer) && timer.IsNull);
                        waits.Add(new StartWait(lifetime, task, of, calls, waiting, MayEnd: timed || linked || another));
                    }
                }
            }
        }

        return new StartWaits(waits, undecided, missing);

        List<(ClrObject Task, ulong Source)> CompletedBy(ClrObject lifetime, ClrObject callback, ClrObject state)
        {
            if (context.Session is not { } session)
            {
                return [];
            }

            completed ??= new CompletedSources(session, context.Runtime);
            List<(ClrObject, ulong)> tasks = [];
            (IReadOnlySet<ulong> sources, IReadOnlySet<string> notRead) = completed.By(callback, state);
            if (notRead.Count > 0 && !undecided.Contains(lifetime))
            {
                undecided.Add(lifetime);
            }

            missing.UnionWith(notRead);
            foreach (ulong source in sources)
            {
                if (context.Runtime.Heap.GetObject(source).TryReadObjectField("_task", out ClrObject task) && task.IsValid)
                {
                    tasks.Add((task, source));
                }
            }

            return tasks;
        }
    }

    /// <summary>The waits by the method that the host waits for and the one that awaits the task: one group for each finding, in name order.</summary>
    public static List<List<StartWait>> Groups(IEnumerable<StartWait> waits) =>
        [
            .. waits
                .GroupBy(static w => (Start: w.Calls[^1].Call.Method, Waiting: w.Calls[0].Call.Method))
                .OrderBy(static g => g.Key.Start, StringComparer.Ordinal)
                .ThenBy(static g => g.Key.Waiting, StringComparer.Ordinal)
                .Select(static g => g.ToList()),
        ];

    /// <summary>
    /// The finding on calls of the same methods: the call that awaits the task, the one that the host waits for, and how
    /// <c>ApplicationStarted</c> leads to the task.
    /// </summary>
    public static Finding Report(RuleContext context, IReadOnlyList<StartWait> waits, HeapHolders holders, string[] caveatIds)
    {
        string waiting = waits[0].Calls[0].Call.Method;
        string start = waits[0].Calls[^1].Call.Method;
        string count = RuleSupport.Count(waits.Count, "call", "calls");
        string waitingId = context.AddEvidence(AsyncHangRule.Calls(
            context, waiting, [.. waits.Select(static w => w.Calls[0])], $"{count} of {waiting} that {(waits.Count == 1 ? "awaits" : "await")} a task which only goes on when ApplicationStarted is signaled"));
        string startId = start == waiting ? waitingId : context.AddEvidence(AsyncHangRule.Calls(
            context, start, [.. waits.Select(static w => w.Calls[^1])], $"{count} of {start} that the host waits for before it signals ApplicationStarted"));
        string? pathId = holders.ChainTo(waits[0].Lifetime.Address) is { } chain && context.Heap.FindPath(waits[0].Lifetime.Address, waits[0].Task.Address) is { } path
            ? context.AddEvidence(context.Heap.DescribePath(chain.Root, [.. chain.Path, .. path.Skip(1)], "How the host's lifetime, through ApplicationStarted, leads to the task that the call awaits"))
            : null;
        bool never = waits.All(w => w.NeverEnds(context, () => holders));
        MessageArgument first = new() { Text = start, EvidenceId = startId };
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            never ? Confidence.High : Confidence.Medium,
            arguments: start == waiting ? [first] : [first, new MessageArgument { Text = waiting, EvidenceId = waitingId }],
            subjects: [.. new[] { start, waiting }.Distinct().Select(Subject.Method)],
            evidenceIds: [.. new[] { startId, waitingId, pathId }.OfType<string>().Distinct(), .. caveatIds],
            messageFormat: start == waiting ? Itself : Of,
            doubt: never ? null : "Something else may end the wait, such as a time limit or other code of the program that completes the task; then the start goes on.");
    }

    /// <summary>
    /// Whether nothing but callbacks of cancellation tokens can end the wait: the others among them, such as one of the
    /// token that <c>StartAsync</c> gets, run when the start is given up.
    /// </summary>
    public bool NeverEnds(RuleContext context, Func<HeapHolders> holders) => !MayEnd && (Source == 0 || OnlyTokensLeadToIt(context, holders()));

    private bool OnlyTokensLeadToIt(RuleContext context, HeapHolders holders)
    {
        HashSet<ulong> seen = [Source, Task.Address];
        Stack<ulong> pending = new([Source, Task.Address]);
        while (pending.TryPop(out ulong held))
        {
            foreach ((GraphRoot? root, ulong referrer) in holders.ReferrersOf(held))
            {
                if (root is not null)
                {
                    return false;
                }

                if (Waiting.Contains(referrer) || !seen.Add(referrer))
                {
                    continue;
                }

                ClrObject holder = context.Runtime.Heap.GetObject(referrer);
                if (holder.Type?.DisplayName == ClrHosts.CallbackType)
                {
                    continue;
                }

                if (!holder.IsDelegate && holder.Type?.DisplayName?.Contains(Closure, StringComparison.Ordinal) != true)
                {
                    return false;
                }

                pending.Push(referrer);
            }
        }

        return true;
    }

    /// <summary>
    /// The calls of the program between <paramref name="task"/> and the start of the host of <paramref name="lifetime"/>,
    /// the innermost first, what waits for the task up to there, and whether another task than each of those between can
    /// let the start go on; null when the start does not wait for the task.
    /// </summary>
    internal static (List<(AsyncHangRule.Call, ClrObject)> Calls, HashSet<ulong> Waiting, bool Another)? ToTheStart(RuleContext context, ClrObject task, ClrObject lifetime)
    {
        ValueTaskWaits valueTasks = context.ValueTaskWaits;
        Dictionary<ulong, ClrObject> from = new() { [task.Address] = default };
        Queue<ClrObject> pending = new([task]);
        while (pending.TryDequeue(out ClrObject current) && from.Count < MaxVisited)
        {
            foreach (ClrObject waiter in valueTasks.Continuing(current))
            {
                if (waiter.IsValid && from.TryAdd(waiter.Address, current))
                {
                    if (IsStart(waiter))
                    {
                        return Between(waiter);
                    }

                    pending.Enqueue(waiter);
                }
            }
        }

        return null;

        bool IsStart(ClrObject waiter) => waiter.Type?.DisplayName is { } name && ClrTasks.AsyncMethod(name) is { } method
            ? method == ClrHosts.StartMethod && ClrHosts.ReferencesHostOf(waiter, lifetime)
            : context.RuntimeAsync.Of(waiter)?.Methods.Any(IsStartOf) == true;

        bool IsStartOf(SuspendedMethod method) => method.Name == ClrHosts.StartMethod && ClrHosts.ReferencesHostOf(method.Continuation, lifetime);

        (List<(AsyncHangRule.Call, ClrObject)>, HashSet<ulong>, bool) Between(ClrObject start)
        {
            List<ClrObject> path = [];
            for (ClrObject at = start; at.Address != task.Address; at = from[at.Address])
            {
                path.Add(at);
            }

            path.Reverse();
            HashSet<ulong> waiting = [.. from.Keys];
            List<(AsyncHangRule.Call, ClrObject)> calls = [];
            ClrObject awaited = task;
            foreach (ClrObject waiter in path)
            {
                if (context.RuntimeAsync.Of(waiter) is { } call)
                {
                    waiting.Add(call.Leaf?.Address ?? 0);
                    foreach (SuspendedMethod method in call.Methods.TakeWhile(m => !IsStartOf(m)))
                    {
                        waiting.Add(method.Continuation.Address);
                        if (AsyncHangRule.ProgramCall(call, method) is { } found)
                        {
                            calls.Add((found, awaited));
                        }

                        awaited = method.Continuation;
                    }
                }
                else if (waiter.Type is { } type && ClrTasks.IsTask(type))
                {
                    calls.AddRange(AsyncHangRule.CallsOf(waiter, context.RuntimeAsync, waiting).Select(c => (c.Call, awaited)));
                }

                awaited = waiter.Type is { } ofWaiter && ClrTasks.IsTask(ofWaiter) ? waiter : awaited;
            }

            return (calls, waiting, path.Any(ValueTaskWaits.MayEndBefore));
        }
    }
}
