// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// Async calls that await each other in a circle: each waits for the task of the one before it, and the first for that of
/// the last, so none can complete, whatever else references their tasks. A call whose own task it awaits is a circle of one.
/// </summary>
/// <param name="Tasks">The tasks of the circle: those of its calls, and of what stands between them, such as <c>Task.WhenAll</c>.</param>
/// <param name="Calls">The calls of the program's async methods in the circle, each with the task of the circle that it awaits.</param>
/// <param name="Above">The calls of the program that wait for a call of the circle, on each path up the first; null when they were not followed.</param>
/// <param name="Objects">Every object that waits for the circle to end, those of its own calls among them.</param>
internal sealed record AsyncCircle(
    IReadOnlyList<ClrObject> Tasks, IReadOnlyList<(AsyncHangRule.Call Call, ClrObject Awaited)> Calls, IReadOnlyList<AsyncHangRule.Call>? Above, IReadOnlySet<ulong> Objects)
{
    // Of how many tasks of a circle the search looks for what keeps them alive.
    private const int MaxPathTargets = 4;

    // How many methods of a circle its message names.
    private const int MaxNamed = 5;

    public static readonly CompositeFormat EachOther = CompositeFormat.Parse("{0} of {1} await each other in {2}, so they wait forever.");

    public static readonly CompositeFormat EachOtherAndMore = CompositeFormat.Parse("{0} of {1} await each other in {2}, so they wait forever, and so do {3} that wait for them.");

    public static readonly CompositeFormat Itself = CompositeFormat.Parse("{0} of {1} waits forever: it awaits its own task, directly or through others.");

    public static readonly CompositeFormat ItselfAndMore = CompositeFormat.Parse("{0} of {1} waits forever: it awaits its own task, directly or through others. So do {2} that wait for it.");

    public static readonly CompositeFormat Themselves = CompositeFormat.Parse("{0} of {1} wait forever: each awaits its own task, directly or through others.");

    public static readonly CompositeFormat ThemselvesAndMore = CompositeFormat.Parse("{0} of {1} wait forever: each awaits its own task, directly or through others. So do {2} that wait for them.");

    /// <summary>
    /// The circles among the live tasks and the sources of a <c>ValueTask</c> that have not completed, with what waits for
    /// them, which takes its objects from <paramref name="budget"/>. A task that can complete without the one it waits for,
    /// such as the promise of <c>Task.WhenAny</c>, is in none.
    /// </summary>
    public static List<AsyncCircle> Find(RuleContext context, ref int budget, CancellationToken cancellationToken)
    {
        ClrHeap heap = context.Runtime.Heap;
        ValueTaskWaits valueTasks = context.ValueTaskWaits;
        IEnumerable<ulong> starts = context.Instances.Of(InstanceKind.Task).Where(static t => IsPending(t))
            .Concat(valueTasks.Sources)
            .Select(static o => o.Address)
            .Where(context.Heap.IsLive);
        List<AsyncCircle> circles = [];
        foreach (List<ulong> nodes in Circles.Find(starts, Next, cancellationToken))
        {
            HashSet<ulong> inCircle = [.. nodes];
            ClrObject[] tasks = [.. nodes.Select(heap.GetObject).Where(IsAwaited)];
            Dictionary<ulong, ClrObject> awaited = [];
            foreach (ClrObject task in tasks)
            {
                foreach (ClrObject waiter in WaitersOf(task, inCircle))
                {
                    awaited.TryAdd(waiter.Address, task);
                }
            }

            HashSet<ulong> objects = [.. nodes];
            List<(AsyncHangRule.Call, ClrObject)> calls = [];
            foreach (ClrObject task in tasks)
            {
                calls.AddRange(AsyncHangRule.CallsOf(task, context.RuntimeAsync, objects).Select(c => (c.Call, c.Awaited ?? awaited.GetValueOrDefault(task.Address, task))));
            }

            AsyncHangRule.WaitChain? above = AsyncHangRule.Chain(tasks, context.RuntimeAsync, valueTasks, ref budget, cancellationToken);
            objects.UnionWith(above?.Objects ?? []);
            circles.Add(new AsyncCircle(tasks, calls, above?.Calls, objects));
        }

        return circles;

        ulong[] Next(ulong address) => [.. valueTasks.Waiting(heap.GetObject(address)).Where(static o => o.Type is { } type && (!ClrTasks.IsTask(type) || IsPending(o))).Select(static o => o.Address)];

        // A task, or the source of a ValueTask, and not what leads from one to the next, such as a list of continuations.
        bool IsAwaited(ClrObject node) => (node.Type is { } type && ClrTasks.IsTask(type)) || valueTasks.WaitingFor(node.Address).Count > 0;

        // The tasks of the circle that a task of it leads to, through what stands between them.
        List<ClrObject> WaitersOf(ClrObject task, HashSet<ulong> inCircle)
        {
            List<ClrObject> waiters = [];
            HashSet<ulong> seen = [];
            Stack<ClrObject> pending = new([task]);
            while (pending.TryPop(out ClrObject current))
            {
                foreach (ClrObject next in valueTasks.Waiting(current).Where(o => inCircle.Contains(o.Address) && seen.Add(o.Address)))
                {
                    if (IsAwaited(next))
                    {
                        waiters.Add(next);
                    }
                    else
                    {
                        pending.Push(next);
                    }
                }
            }

            return waiters;
        }

        static bool IsPending(ClrObject task) => ClrTasks.State(task) is { } state && (state & ClrTasks.Completed) == 0;
    }

    /// <summary>The circles that calls of the same methods make, those with the most calls first; none for a circle of .NET's calls alone.</summary>
    public static List<List<AsyncCircle>> Groups(IEnumerable<AsyncCircle> circles) =>
        [
            .. circles
                .Where(static c => c.Calls.Count > 0)
                .GroupBy(static c => (Methods: string.Join('\n', Methods(c)), One: c.Calls.Count == 1))
                .Select(static g => g.ToList())
                .OrderByDescending(static g => g.Sum(static c => c.Calls.Count))
                .ThenBy(static g => Methods(g[0]).First(), StringComparer.Ordinal),
        ];

    /// <summary>
    /// The finding on circles of the same methods. The evidence is the calls of each method, each with the task of the
    /// circle it awaits, how many more calls wait for them, and what keeps a task of theirs alive.
    /// </summary>
    public static Finding Report(RuleContext context, IReadOnlyList<AsyncCircle> circles, string[] caveatIds, CancellationToken cancellationToken)
    {
        string[] methods = [.. Methods(circles[0])];
        bool itself = circles[0].Calls.Count == 1;
        List<(AsyncHangRule.Call Call, ClrObject Awaited)> calls = [.. circles.SelectMany(static c => c.Calls)];
        string count = RuleSupport.Count(calls.Count, "call", "calls");
        string[] callIds =
        [
            .. calls.GroupBy(static c => c.Call.Method).OrderBy(static g => g.Key, StringComparer.Ordinal).Select(g => context.AddEvidence(AsyncHangRule.Calls(
                context, g.Key, [.. g], $"{RuleSupport.Count(g.Count(), "call", "calls")} of {g.Key} that {(g.Count() == 1 ? "awaits" : "await")} "
                    + (itself ? $"{(g.Count() == 1 ? "its" : "their")} own task, directly or through others" : "a task that waits for the call itself")))),
        ];

        HashSet<ulong> own = [.. calls.Select(static c => c.Call.Address)];
        int above = circles.SelectMany(static c => c.Above ?? []).Select(static c => c.Address).Where(a => !own.Contains(a)).Distinct().Count();
        string more = RuleSupport.Count(above, "more call", "more calls");
        string? moreId = above == 0 ? null : context.AddEvidence(new CounterEvidence
        {
            Title = $"{more} of the program {(above == 1 ? "waits" : "wait")} for {(calls.Count == 1 ? "it" : "them")}, and so {(above == 1 ? "waits" : "wait")} forever too",
            Name = "calls-waiting-for-the-circle",
            Value = above,
            Unit = CounterUnit.Count,
        });

        using var holders = new HeapHolders(context.Heap, context.Dominators, cancellationToken);
        string? pathId = PathTo(context.Heap, holders, circles[0], calls.Count == 1 ? "What keeps the call alive" : "What keeps the calls alive") is { } path ? context.AddEvidence(path) : null;

        string named = methods.Length <= MaxNamed ? RuleSupport.List(methods) : $"{string.Join(", ", methods.Take(MaxNamed))} and {methods.Length - MaxNamed} more";
        MessageArgument calling = new() { Text = count, EvidenceId = callIds[0] };
        MessageArgument naming = new() { Text = named, EvidenceId = callIds[0] };
        MessageArgument[] waiting = moreId is null ? [] : [new MessageArgument { Text = more, EvidenceId = moreId }];
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            Confidence.High,
            arguments: itself
                ? [calling, naming, .. waiting]
                : [calling, naming, new MessageArgument { Text = circles.Count == 1 ? "a circle" : $"{Count(circles.Count)} circles", EvidenceId = callIds[0] }, .. waiting],
            subjects: [.. methods.Select(Subject.Method)],
            evidenceIds: [.. callIds, .. new[] { moreId, pathId }.OfType<string>(), .. caveatIds],
            messageFormat: (itself, calls.Count == 1, above == 0) switch
            {
                (false, _, true) => EachOther,
                (false, _, false) => EachOtherAndMore,
                (true, true, true) => Itself,
                (true, true, false) => ItselfAndMore,
                (true, false, true) => Themselves,
                (true, false, false) => ThemselvesAndMore,
            },
            doubt: null);
    }

    private static IEnumerable<string> Methods(AsyncCircle circle) => circle.Calls.Select(static c => c.Call.Method).Distinct().Order(StringComparer.Ordinal);

    // The shortest chain from a root to a task of the circle: the others are reached through the first.
    private static ObjectPathEvidence? PathTo(HeapGraph heap, HeapHolders holders, AsyncCircle circle, string title) =>
        circle.Tasks.Take(MaxPathTargets).Select(t => holders.ChainTo(t.Address)).OfType<RootChain>()
            .OrderBy(static c => c.Root.Kind == RootKind.Stack).ThenBy(static c => c.Path.Count).FirstOrDefault() is { } chain
            ? heap.DescribePath(chain.Root, chain.Path, title)
            : null;
}
