// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// Objects that the program dropped while the threads they started still work on them. A worker that only its own thread
/// knows is common, so what tells is the others of its type: the program keeps those, and these no longer.
/// </summary>
internal static class DroppedWorkers
{
    public static readonly CompositeFormat Message = CompositeFormat.Parse(
        "{0} objects that nothing in use references stay alive only because the threads that run {1} on them go on, while {2} others of their type are kept in {3}.");

    // Each costs a thread, so fewer than of objects with timers matter. Sessions that are just ending are fewer.
    private const int MinDropped = 20;

    // One can be kept by chance, such as the last one that a variable had.
    private const int MinKept = 2;

    // The kept ones looked at to tell where the program keeps them.
    private const int MaxKept = 64;

    /// <summary>The finding on those of one type, the largest group; null when there is none.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="roles">What the heap's objects have to do with async calls.</param>
    /// <param name="gapIds">Evidence that stacks are missing.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static Finding? Find(RuleContext context, AsyncRoles roles, string[] gapIds, CancellationToken cancellationToken)
    {
        var runs = context.Stacks.Activities
            .Where(static a => !a.IsThreadPoolThread && !a.Thread.IsFinalizer && !a.Thread.IsGc)
            .Select(static a => (Stack: HeapGraph.StackRootName(a.Thread.ManagedThreadId), Method: StartedBy(a)))
            .Where(static r => r.Method is { } method && (method.Attributes & MethodAttributes.Static) == 0)
            .GroupBy(static r => ClrMapping.MethodName(r.Method!), StringComparer.Ordinal)
            .Where(static g => g.Count() >= MinDropped + MinKept)
            .SelectMany(static g => g)
            .DistinctBy(static r => r.Stack)
            .ToDictionary(static r => r.Stack, static r => r.Method!, StringComparer.Ordinal);
        if (runs.Count == 0)
        {
            return null;
        }

        HeapGraph heap = context.Heap;
        HeapDominators dominators = context.Dominators;
        ReferenceGraph graph = dominators.Graph;
        List<(int, ListedHandler)> handlers = [];
        for (int root = ReferenceGraph.VirtualRoot + 1; root < graph.FirstObject; root++)
        {
            if (graph.Root(root) is { Kind: RootKind.Stack, Name: var stack } && runs.TryGetValue(stack, out ClrMethod? method) &&
                graph.Graph.Successors(root).ToArray() is var held && held.Where(n => graph.Type(n) is { } type && IsOrDerives(type, method.Type)).ToArray() is [var works])
            {
                ClrObject called = heap.GetObject(graph.Address(works));
                handlers.AddRange(held.Select(item => (0, new ListedHandler(root, item, called, works))));
            }
        }

        // All the threads take the place of one event.
        List<Subscription> subscriptions =
        [
            .. EventSubscribers.Read(heap, dominators, handlers, MinDropped, cancellationToken)
                .Select(static s => s.Subscription)
                .Where(s => graph.Type(s.Subscriber) is { DisplayName: { } name } type && ClrTasks.IsProgramMethod(name) && !ClrClosures.IsClosure(type)),
        ];
        if (EventRetention.Find(graph.Graph, dominators.Index, graph.Size, graph.TypeNumber, roles.Of, subscriptions, MinDropped, maxLeaks: 1, cancellationToken) is not [var dropped, ..])
        {
            return null;
        }

        int[] kept = [.. subscriptions.Select(static s => s.Subscriber).Distinct().Where(s => graph.TypeNumber(s) == dropped.Type).Except(dropped.Subscribers)];
        if (kept.Length < MinKept)
        {
            return null;
        }

        using var holders = new HeapHolders(heap, dominators, cancellationToken);
        var place = kept.Take(MaxKept).Select(k => PlaceOf(heap, holders, graph.Address(k))).OfType<ProgramPlace>()
            .GroupBy(static p => p).OrderByDescending(static g => g.Count()).ThenBy(static g => g.Key.Name, StringComparer.Ordinal).FirstOrDefault();
        return place?.Count() >= MinKept
            ? Report(context, dropped, kept.Length, ExcessiveThreadsRule.StartedIn(FramesOf(context, graph, dropped)) ?? ClrMapping.MethodName(runs[graph.Root(dropped.Events[0].Example.List)!.Name]), place.Key, gapIds)
            : null;
    }

    private static Finding Report(RuleContext context, EventLeak dropped, int kept, string method, ProgramPlace place, string[] gapIds)
    {
        HeapGraph heap = context.Heap;
        ReferenceGraph graph = context.Dominators.Graph;
        string typeName = graph.Types[dropped.Type].DisplayName ?? HeapGraph.UnknownType;
        string count = Count(dropped.Subscribers.Count);
        var first = new FirstAddresses();
        foreach (int worker in dropped.Subscribers)
        {
            first.Add(graph.Address(worker));
        }

        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{count} {ShortName(typeName)} objects that only the stacks of their own threads keep alive",
            Name = "objects-kept-alive-by-threads",
            Value = dropped.Subscribers.Count,
            Unit = CounterUnit.Count,
            Objects = first.Objects(context.Runtime.Heap),
        });
        string keptId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Count(kept)} {ShortName(typeName)} {(kept == 1 ? "object" : "objects")} with such a thread that the program still has",
            Name = "objects-kept-by-the-program",
            Value = kept,
            Unit = CounterUnit.Count,
        });
        string bytesId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Bytes(dropped.Bytes)} kept alive by the dropped objects and what only they and their threads reference",
            ExactTitle = $"{ExactBytes(dropped.Bytes)} kept alive by the dropped objects and what only they and their threads reference",
            Name = "bytes-kept-alive-by-threads",
            Value = dropped.Bytes,
            Unit = CounterUnit.Bytes,
        });
        string[] stackIds = GroupOf(context, graph, dropped) is { } group ? [context.AddEvidence(group)] : [];
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            GivenStackGaps(Confidence.Medium, heap.UnscannedThreads.Count),
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = method, EvidenceId = stackIds.FirstOrDefault() ?? countId },
                new MessageArgument { Text = Count(kept), EvidenceId = keptId },
                new MessageArgument { Text = place.Name, EvidenceId = keptId },
            ],
            subjects: [Subject.Method(method), Subject.Type(typeName), place.Subject],
            evidenceIds: [countId, keptId, bytesId, .. stackIds, .. gapIds],
            messageFormat: Message,
            doubt: DoubtGivenStackGaps("One dump cannot show whether something is about to end these threads.", heap.UnscannedThreads.Count));
    }

    private static IReadOnlyList<Frame> FramesOf(RuleContext context, ReferenceGraph graph, EventLeak dropped) => GroupOf(context, graph, dropped)?.Frames ?? [];

    private static ThreadGroupEvidence? GroupOf(RuleContext context, ReferenceGraph graph, EventLeak dropped)
    {
        string stack = graph.Root(dropped.Events[0].Example.List)!.Name;
        return context.Stacks.Activities.FirstOrDefault(a => HeapGraph.StackRootName(a.Thread.ManagedThreadId) == stack) is { } thread ? context.Stacks.GroupOf(thread.Thread) : null;
    }

    // The program's method that the thread began with.
    private static ClrMethod? StartedBy(ThreadActivity thread) =>
        thread.Frames.Select(static f => f.Method).OfType<ClrMethod>()
            .LastOrDefault(static m => RuleSupport.IsProgramFrame(ClrMapping.MethodName(m), ClrMapping.FileName(m.Type.Module.Name)));

    private static bool IsOrDerives(ClrType type, ClrType from)
    {
        for (ClrType? each = type; each is not null; each = each.BaseType)
        {
            if (each.MethodTable == from.MethodTable)
            {
                return true;
            }
        }

        return false;
    }

    // Where the program keeps an object, besides the stack of its thread.
    private static ProgramPlace? PlaceOf(HeapGraph heap, HeapHolders holders, ulong address) =>
        holders.ReferrersOf(address).Where(static r => r.Object != 0).Take(MaxKept)
            .Select(r => holders.ChainTo(r.Object) is { } chain ? ProgramPlace.On(heap, chain with { Path = [.. chain.Path, address] }) : null)
            .FirstOrDefault(static p => p is not null);
}
