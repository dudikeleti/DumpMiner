// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// Cancellation token sources whose work is over and that nothing disposed: the timer of the time-out keeps each one, its
/// callbacks and what they work on until the time-out goes off.
/// </summary>
internal static class DroppedTimeOuts
{
    public static readonly CompositeFormat Message = CompositeFormat.Parse(
        "{0} cancellation token sources that nothing in use references stay alive until their time-outs, because nothing disposed them, and keep {1} alive.");

    public static readonly CompositeFormat MessageWithCallback = CompositeFormat.Parse(
        "{0} cancellation token sources that nothing in use references stay alive until their time-outs, because nothing disposed them, and keep {1} alive with what the callback {2} works on.");

    private const string Source = "System.Threading.CancellationTokenSource";

    // The callbacks of one source looked at for one of the program's.
    private const int MaxCallbacks = 8;

    /// <summary>The findings on them, the one that keeps the most memory alive first.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="queues">The timers of the runtime.</param>
    /// <param name="roles">What the heap's objects have to do with async calls.</param>
    /// <param name="minObjects">The fewest sources that make a finding.</param>
    /// <param name="gapIds">Evidence that stacks are missing.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static IEnumerable<Finding> Find(RuleContext context, TimerQueues queues, AsyncRoles roles, int minObjects, string[] gapIds, CancellationToken cancellationToken)
    {
        HeapGraph heap = context.Heap;
        ReferenceGraph graph = context.Dominators.Graph;
        List<string> methods = [];
        Dictionary<string, int> numbers = new(StringComparer.Ordinal);
        List<Subscription> subscriptions = [];
        Dictionary<int, ActiveTimer> timers = [];
        foreach (ActiveTimer timer in queues.Timers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (timer.IsPeriodic || timer.State.Type?.DisplayName?.StartsWith(Source, StringComparison.Ordinal) != true ||
                graph.NodeOf(timer.Timer.Address) is not (>= 0 and var list) || graph.NodeOf(timer.State.Address) is not (>= 0 and var source))
            {
                continue;
            }

            string method = CallbackOf(timer.State) ?? "";
            ref int number = ref CollectionsMarshal.GetValueRefOrAddDefault(numbers, method, out bool known);
            if (!known)
            {
                number = methods.Count;
                methods.Add(method);
            }

            timers[source] = timer;
            subscriptions.Add(new Subscription(number, list, source, source, [source], [source]));
        }

        if (subscriptions.Count < minObjects)
        {
            return [];
        }

        IReadOnlyList<EventLeak> dropped = EventRetention.Find(
            graph.Graph, context.Dominators.Index, graph.Size, graph.TypeNumber, roles.Of, subscriptions, minObjects, MaxFindings, cancellationToken);
        long threshold = SignificantBytes(heap.LiveBytes);
        return dropped.Where(d => d.Bytes >= threshold).Select(d => Report(context, d, methods[d.Events[0].Event], timers, gapIds));
    }

    private static Finding Report(RuleContext context, EventLeak dropped, string method, Dictionary<int, ActiveTimer> timers, string[] gapIds)
    {
        HeapGraph heap = context.Heap;
        ReferenceGraph graph = context.Dominators.Graph;
        string count = Count(dropped.Subscribers.Count);
        string bytes = Bytes(dropped.Bytes);
        var first = new FirstAddresses();
        foreach (int source in dropped.Subscribers)
        {
            first.Add(graph.Address(source));
        }

        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{count} CancellationTokenSource objects that only the timers of their time-outs keep alive, set to go off after up to {Duration(dropped.Subscribers.Max(s => timers[s].DueTime))}",
            Name = "objects-kept-alive-by-time-outs",
            Value = dropped.Subscribers.Count,
            Unit = CounterUnit.Count,
            Objects = first.Objects(context.Runtime.Heap),
        });
        string bytesId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{bytes} kept alive by those objects and what only they reference",
            ExactTitle = $"{ExactBytes(dropped.Bytes)} kept alive by those objects and what only they reference",
            Name = "bytes-kept-alive-by-time-outs",
            Value = dropped.Bytes,
            Unit = CounterUnit.Bytes,
        });

        MessageArgument[] arguments = [new() { Text = count, EvidenceId = countId }, new() { Text = bytes, ExactText = ExactBytes(dropped.Bytes), EvidenceId = bytesId }];
        ClrObject example = timers[dropped.Events[0].Example.Subscriber].State;
        Subject[] subjects = method.Length == 0 ? [Subject.Type(Source)]
            : WorksOn(example) is { } target ? [Subject.Method(method), Subject.Type(target), Subject.Type(Source)]
            : [Subject.Method(method), Subject.Type(Source)];
        return context.CreateFinding(
            FindingRole.Cause,
            SeverityOf(dropped.Bytes, heap.LiveBytes),
            GivenStackGaps(Confidence.Medium, heap.UnscannedStacks),
            arguments: method.Length == 0 ? arguments : [.. arguments, new MessageArgument { Text = method, EvidenceId = countId }],
            subjects: subjects,
            evidenceIds: [countId, bytesId, .. gapIds],
            messageFormat: method.Length == 0 ? Message : MessageWithCallback,
            doubt: DoubtGivenStackGaps("The memory is freed as the time-outs go off, so it only matters when sources are made faster than that.", heap.UnscannedStacks));
    }

    // The program's method that a time-out calls: the first that code registered with the source's token.
    private static string? CallbackOf(ClrObject source) =>
        Registered(source).Select(static d => ClrDelegates.Method(d) is { } method ? Subject.Method(ClrMapping.MethodName(method)).Id : null)
            .FirstOrDefault(static name => name is not null && ClrTasks.IsProgramMethod(name));

    private static string? WorksOn(ClrObject source) =>
        Registered(source).Select(static d => ClrDelegates.Target(d) is { Type: { DisplayName: { } name } type } && !ClrClosures.IsClosure(type) ? name : null)
            .FirstOrDefault(static name => name is not null && ClrTasks.IsProgramMethod(name));

    // Register(Action) passes the delegate as the state of a callback of .NET's own.
    private static IEnumerable<ClrObject> Registered(ClrObject source)
    {
        if (!source.TryReadObjectField("_registrations", out ClrObject registrations) || !registrations.IsValid || !registrations.TryReadObjectField("Callbacks", out ClrObject node))
        {
            yield break;
        }

        for (int i = 0; i < MaxCallbacks && node is { IsValid: true, Type: not null }; i++)
        {
            foreach (string field in (string[])["CallbackState", "Callback"])
            {
                if (node.TryReadObjectField(field, out ClrObject called) && called is { IsValid: true, Type: { } type } && ClrDelegates.IsDelegate(type))
                {
                    yield return called;
                }
            }

            if (!node.TryReadObjectField("Next", out ClrObject next))
            {
                yield break;
            }

            node = next;
        }
    }

    /// <summary>A time as text, such as "45 minutes".</summary>
    public static string Duration(uint milliseconds) => milliseconds switch
    {
        >= 2 * 60 * 60 * 1000 => $"{Count(milliseconds / (60 * 60 * 1000))} hours",
        >= 2 * 60 * 1000 => $"{Count(milliseconds / (60 * 1000))} minutes",
        >= 2 * 1000 => $"{Count(milliseconds / 1000)} seconds",
        _ => $"{Count(milliseconds)} ms",
    };
}
