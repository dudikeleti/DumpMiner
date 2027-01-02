// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// Objects that the program is done with, but whose timer, delay or time-out still waits to go off and keeps them until
/// then. Work that only a timer knows of is common, such as a reminder for next week, so what tells is the others of their
/// type: the program keeps those, and these no longer.
/// </summary>
internal static class OutlivedTimers
{
    public static readonly CompositeFormat Message = CompositeFormat.Parse(
        "{0} objects that nothing in use references stay alive until their timers go off, because nothing stopped those, while {1} others of their type are kept in {2}.");

    // One can be kept by chance, such as the last one that a variable had.
    private const int MinKept = 2;

    // The kept ones looked at to tell where the program keeps them.
    private const int MaxKept = 64;

    // Objects that are freed sooner than this many milliseconds after their work ended are not worth stopping a timer for.
    private const uint MinDueTime = 60_000;

    // The objects between a timer and what it is for: the task or token source it completes, delegates and what lambdas captured.
    private const int MaxLinks = 64;

    /// <summary>The finding on the type with the most of them; null when there is none.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="queues">The timers of the runtime.</param>
    /// <param name="roles">What the heap's objects have to do with async calls.</param>
    /// <param name="minObjects">The fewest objects that make a finding.</param>
    /// <param name="gapIds">Evidence that stacks are missing.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static Finding? Find(RuleContext context, TimerQueues queues, AsyncRoles roles, int minObjects, string[] gapIds, CancellationToken cancellationToken)
    {
        HeapGraph heap = context.Heap;
        HeapDominators dominators = context.Dominators;
        ReferenceGraph graph = dominators.Graph;
        Dictionary<int, ActiveTimer> dropped = [];
        HashSet<int> kept = [];
        foreach (ActiveTimer timer in queues.Timers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (timer.IsPeriodic || timer.DueTime is < MinDueTime or uint.MaxValue)
            {
                continue;
            }

            foreach ((int node, bool isOnlyHere) in WorksOn(heap, dominators, roles, timer))
            {
                if (isOnlyHere)
                {
                    dropped.TryAdd(node, timer);
                }
                else
                {
                    kept.Add(node);
                }
            }
        }

        ILookup<int, int> keptOfType = kept.ToLookup(graph.TypeNumber);
        if (dropped.Keys.GroupBy(graph.TypeNumber)
                .Where(g => g.Count() >= minObjects && keptOfType[g.Key].Count() is >= MinKept and var others && others < g.Count())
                .OrderByDescending(static g => g.Count()).ThenBy(g => graph.Types[g.Key].DisplayName, StringComparer.Ordinal)
                .FirstOrDefault() is not { } most)
        {
            return null;
        }

        using var holders = new HeapHolders(heap, dominators, cancellationToken);
        int[] same = [.. keptOfType[most.Key]];
        var place = same.Take(MaxKept).Select(k => PlaceOf(heap, holders, graph.Address(k))).OfType<ProgramPlace>()
            .GroupBy(static p => p).OrderByDescending(static g => g.Count()).ThenBy(static g => g.Key.Name, StringComparer.Ordinal).FirstOrDefault();
        return place?.Count() >= MinKept ? Report(context, holders, [.. most.Select(node => (node, dropped[node]))], same.Length, place.Key, gapIds) : null;
    }

    // The program's objects that a timer leads to, and whether nothing else does; none when an async call waits for it,
    // which goes on when the time is over.
    private static List<(int Node, bool IsOnlyHere)> WorksOn(HeapGraph heap, HeapDominators dominators, AsyncRoles roles, ActiveTimer timer)
    {
        ReferenceGraph graph = dominators.Graph;
        int start = graph.NodeOf(timer.Timer.Address);
        List<(int Node, bool IsOnlyHere)> found = [];
        HashSet<int> only = [start];
        HashSet<int> seen = [start];
        Queue<int> links = [];
        foreach (ClrObject called in new[] { timer.State, timer.Callback })
        {
            if (graph.NodeOf(called.Address) is >= 0 and var node && start >= 0)
            {
                Add(node);
            }
        }

        while (links.TryDequeue(out int link))
        {
            foreach (int child in graph.Graph.Successors(link))
            {
                if (seen.Count > MaxLinks || !Add(child))
                {
                    return [];
                }
            }
        }

        return found;

        // False for a call that waits.
        bool Add(int node)
        {
            if (!seen.Add(node) || graph.Type(node) is not { IsString: false, IsValueType: false, DisplayName: { } name } type)
            {
                return true;
            }

            if (roles.Of(node) == AsyncRole.Call)
            {
                return false;
            }

            bool isOnlyHere = dominators.Index.IsDeadEnd(node) || (dominators.Index.KeptNumber(node) >= 0 && only.Contains(dominators.Index.Dominator(node)));
            if (isOnlyHere)
            {
                only.Add(node);
            }

            if (ClrDelegates.IsDelegate(type) || ClrClosures.IsClosure(type) || IsOfTimers(name))
            {
                links.Enqueue(node);
            }
            else if (ClrTasks.IsProgramMethod(name) && !type.IsArray)
            {
                found.Add((node, isOnlyHere));
            }

            return true;
        }
    }

    // What .NET puts between a timer and the program's objects. The context that flows with a call leads to objects of
    // whatever started it.
    private static bool IsOfTimers(string type) =>
        (type.StartsWith("System.Threading.", StringComparison.Ordinal) && !type.StartsWith("System.Threading.ExecutionContext", StringComparison.Ordinal) && !type.StartsWith("System.Threading.AsyncLocal", StringComparison.Ordinal)) ||
        type.StartsWith("System.Timers.", StringComparison.Ordinal) || type.StartsWith("System.TimeProvider", StringComparison.Ordinal);

    // Where the program keeps an object, besides what its timer leads through.
    private static ProgramPlace? PlaceOf(HeapGraph heap, HeapHolders holders, ulong address) =>
        holders.ReferrersOf(address)
            .Where(r => r.Object != 0 && heap.GetObject(r.Object).Type is { } type && !ClrDelegates.IsDelegate(type) && !ClrClosures.IsClosure(type) && ClrTasks.AsyncMethod(type.DisplayName ?? "") is null)
            .Take(MaxKept)
            .Select(r => holders.ChainTo(r.Object) is { } chain ? ProgramPlace.On(heap, chain with { Path = [.. chain.Path, address] }) : null)
            .FirstOrDefault(static p => p is not null);

    private static Finding Report(RuleContext context, HeapHolders holders, IReadOnlyList<(int Node, ActiveTimer Timer)> dropped, int kept, ProgramPlace place, string[] gapIds)
    {
        HeapGraph heap = context.Heap;
        ReferenceGraph graph = context.Dominators.Graph;
        RetainedIndex index = context.Dominators.Index;
        string typeName = graph.Type(dropped[0].Node)!.DisplayName!;
        string count = Count(dropped.Count);
        long bytes = dropped.Sum(d => index.IsDeadEnd(d.Node) ? index.DeadEndBytes(d.Node) : index.Retained(d.Node));
        var first = new FirstAddresses();
        foreach ((int node, _) in dropped)
        {
            first.Add(graph.Address(node));
        }

        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{count} {ShortName(typeName)} objects that only timers keep alive, set to go off after up to {DroppedTimeOuts.Duration(dropped.Max(static d => d.Timer.DueTime))}",
            Name = "objects-kept-alive-by-timers",
            Value = dropped.Count,
            Unit = CounterUnit.Count,
            Objects = first.Objects(context.Runtime.Heap),
        });
        string keptId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Count(kept)} {ShortName(typeName)} objects with such a timer that the program still has",
            Name = "objects-kept-by-the-program",
            Value = kept,
            Unit = CounterUnit.Count,
        });
        string bytesId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Bytes(bytes)} kept alive by the dropped objects and what only they reference",
            ExactTitle = $"{ExactBytes(bytes)} kept alive by the dropped objects and what only they reference",
            Name = "bytes-kept-alive-by-timers",
            Value = bytes,
            Unit = CounterUnit.Bytes,
        });
        (int example, ActiveTimer timer) = dropped[0];
        string[] pathIds = holders.ChainTo(timer.QueueObject.Address) is { } chain && heap.FindPath(timer.Timer.Address, graph.Address(example)) is { } path
            ? [context.AddEvidence(heap.DescribePath(chain.Root, [.. chain.Path, .. path], $"How a timer reaches a {ShortName(typeName)}"))]
            : [];
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            GivenStackGaps(Confidence.Medium, heap.UnscannedStacks),
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = Count(kept), EvidenceId = keptId },
                new MessageArgument { Text = place.Name, EvidenceId = keptId },
            ],
            subjects: [Subject.Type(typeName), place.Subject],
            evidenceIds: [countId, keptId, bytesId, .. pathIds, .. gapIds],
            messageFormat: Message,
            doubt: DoubtGivenStackGaps("The objects are freed as their timers go off, so it only matters when they are dropped faster than that.", heap.UnscannedStacks));
    }
}
