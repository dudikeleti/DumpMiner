// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0105: periodic timers keep alive objects that the program dropped without disposing the timers.</summary>
internal sealed class TimerLeakRule : IRule
{
    // A few objects that live as long as their own timers can be by design; this many with one callback are not.
    private const int MinObjects = 100;

    // How many references, closest first, to read from an object and what only it keeps alive when looking for the
    // timer it holds; a timer is usually one of its fields.
    private const int MaxOwnedReferences = 4096;

    // Delegates and closures nest this deep at most in practice; a deeper chain is damage.
    private const int MaxDepth = 8;

    // The compiler-generated class of a lambda that captures variables; its fields hold what it captured.
    private const string Closure = "+<>c__DisplayClass";

    // A closure that captures the object whose method it calls keeps the object in this field.
    private const string CapturedThis = "<>4__this";

    private const string Incomplete = "Some lists of timers could not be read to their end, so there can be more.";

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0105",
        Title = "Timer leak",
        Problem = "timer-leak",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports objects that only their own timers keep alive: objects that started a periodic "
            + "System.Threading.Timer or System.Timers.Timer, hold it, and were dropped without disposing it. The "
            + "runtime's timer queue references every timer that has not been disposed, the timer its callback and "
            + "state, and the callback the object, so the object and everything only it references stay in memory, and "
            + "the callback keeps running, until the process ends. An object counts when nothing but the timer "
            + "references it, through its callback or its state, and nothing outside the object can still stop the "
            + "timer: the object, or what only it references, holds the timer, and nothing else holds a "
            + "System.Threading.Timer; or nothing at all holds a started System.Timers.Timer. A lambda stands for the "
            + "object it runs for, or for a captured variable that holds the timer. One finding per callback method "
            + "with at least 100 such objects, at most 5 findings.",
        MessageFormat = CompositeFormat.Parse("{0} objects that nothing else references stay alive only because periodic timers that call {1} hold them."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        // An object referenced from memory the dump lacks would look dropped.
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        TimerQueues queues = ClrTimers.Read(context.Runtime, cancellationToken)
            ?? throw new InvalidOperationException("The runtime's timer queue has fields this version does not read.");
        HeapGraph heap = context.Heap;
        Dictionary<ulong, ulong> held = ClrTimers.HeldTimers(context.Instances, heap);
        Dictionary<string, Dictionary<ulong, ClrObject>> dropped = new(StringComparer.Ordinal);
        int checkedTimers = 0;
        foreach (ActiveTimer timer in queues.Periodic)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClrObject? timersTimer = ClrTimers.TimersTimerOf(timer);

            // What code holds to stop the timer. A System.Threading.Timer that nothing holds stops when it is finalized.
            ulong handle = timersTimer?.Address ?? held.GetValueOrDefault(timer.Timer.Address);
            if (handle == 0)
            {
                continue;
            }

            checkedTimers++;

            // The runtime does not reference a System.Threading.Timer, so a second reference is a second holder, which can
            // still dispose it. A System.Timers.Timer is also referenced by its own callback: when that is all, nothing
            // holds it, and nothing can ever stop it.
            bool singleReferrer = heap.HasSingleReferrer(handle);
            if (timersTimer is null && !singleReferrer)
            {
                continue;
            }

            bool unheld = timersTimer is not null && singleReferrer;
            IEnumerable<ClrObject> callbacks = timersTimer is { } elapsedOwner ? ClrTimers.ElapsedHandlers(elapsedOwner) : [timer.Callback];
            foreach (ClrObject callback in callbacks)
            {
                // A System.Timers.Timer passes its own cookie as the state, which is no object of the program.
                ClrObject state = timersTimer is null ? timer.State : default;
                if (Starter(heap, callback, state, handle, unheld, method: null, depth: 0) is var (owner, method))
                {
                    (CollectionsMarshal.GetValueRefOrAddDefault(dropped, method, out _) ??= []).TryAdd(owner.Address, owner);
                }
            }
        }

        var reported = dropped.Where(static g => g.Value.Count >= MinObjects)
            .OrderByDescending(static g => g.Value.Count)
            .ThenBy(static g => g.Key, StringComparer.Ordinal)
            .Take(MaxFindings)
            .ToList();
        if (reported.Count == 0)
        {
            int largest = dropped.Count == 0 ? 0 : dropped.Values.Max(static owners => owners.Count);
            string message = (queues.Count, checkedTimers, largest) switch
            {
                (0, _, _) => "No timer is running.",
                (var running, 0, _) => $"{Count(running)} {(running == 1 ? "timer is" : "timers are")} running, and none is a periodic timer that the program holds.",
                (_, _, 0) => $"No periodic timer keeps alive an object that nothing else references and whose timer nothing else can stop; {Count(checkedTimers)} periodic {(checkedTimers == 1 ? "timer" : "timers")} checked.",
                _ => $"Periodic timers that call one method keep at most {Count(largest)} {(largest == 1 ? "object" : "objects")} alive that nothing else references and whose timers nothing else can stop, fewer than the {MinObjects} this check reports.",
            };
            return new RuledOut(queues.Complete ? message : $"{message} {Incomplete}");
        }

        string[] gapIds = StackGapEvidence(context, heap);
        Confidence confidence = GivenStackGaps(Confidence.High, heap.UnscannedThreads.Count);
        return new Detected([.. reported.Select(g => Report(context, heap, g.Key, g.Value.Values, queues.Complete, gapIds, confidence))]);
    }

    /// <summary>
    /// The object that started a timer and that only the timer keeps alive, with the method the timer calls on it. From
    /// a callback delegate, the object is the delegate's target, or for a static method, and for a lambda that captures
    /// nothing (which runs on a cached instance of its compiler-generated class), the state passed to the timer. A closure
    /// stands for what it captured: the object it runs for, or a captured variable that holds the timer; a captured
    /// delegate stands for its own target and method. Null when anything else references an object on the way, or when
    /// the object does not hold the timer and something else can then dispose it. <paramref name="unheld"/> says nothing
    /// holds the timer, so the object need not either.
    /// </summary>
    private static (ClrObject Owner, string Method)? Starter(HeapGraph heap, ClrObject obj, ClrObject state, ulong handle, bool unheld, string? method, int depth)
    {
        if (depth == MaxDepth || obj.Type is not { DisplayName: { } typeName } type)
        {
            return null;
        }

        if (obj.IsDelegate)
        {
            ClrObject? target = ClrDelegates.Target(obj);
            bool forState = target is not { Type.DisplayName: { } targetType } || targetType.EndsWith("+<>c", StringComparison.Ordinal);

            // The compiler caches the delegate of a static method or of a lambda that captures nothing in a static field,
            // so such a delegate is shared; only a delegate that leads to its target must have one referrer.
            if (!forState && !heap.HasSingleReferrer(obj.Address))
            {
                return null;
            }

            ClrObject next = forState ? state : target!.Value;
            return Method(obj) is { } called && next.IsValid ? Starter(heap, next, state: default, handle, unheld, called, depth + 1) : null;
        }

        if (method is null || !heap.HasSingleReferrer(obj.Address))
        {
            return null;
        }

        if (!typeName.Contains(Closure, StringComparison.Ordinal))
        {
            return unheld || heap.OwnsReferenceTo(obj.Address, handle, MaxOwnedReferences) ? (obj, method) : null;
        }

        foreach (ClrInstanceField field in type.Fields)
        {
            if (!field.IsObjectReference || field.ReadObject(obj.Address, interior: false) is not { IsValid: true } captured)
            {
                continue;
            }

            // A captured variable is the object a lambda runs for only when it holds the timer.
            bool runsFor = field.Name == CapturedThis || captured.IsDelegate || captured.Type?.DisplayName?.Contains(Closure, StringComparison.Ordinal) == true;
            if (Starter(heap, captured, state: default, handle, unheld && runsFor, method, depth + 1) is { } starter)
            {
                return starter;
            }
        }

        return null;
    }

    private static string? Method(ClrObject @delegate) =>
        ClrDelegates.Method(@delegate) is { } method ? Subject.Method(ClrMapping.MethodName(method)).Id : null;

    private static Finding Report(RuleContext context, HeapGraph heap, string method, Dictionary<ulong, ClrObject>.ValueCollection owners, bool complete, string[] gapIds, Confidence confidence)
    {
        string ownerType = owners.CountBy(static o => o.Type?.DisplayName ?? HeapGraph.UnknownType).MaxBy(static c => c.Value).Key;
        long bytes = owners.Sum(o => heap.RetainedBytes(o.Address));
        string count = Count(owners.Count);
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{count} objects, most of them {ownerType}, that only periodic timers calling {method} keep alive{(complete ? "" : $"; {Incomplete}")}",
            Name = "objects-kept-alive-by-timers",
            Value = owners.Count,
            Unit = CounterUnit.Count,
            Objects = FirstObjects(context.Runtime.Heap, owners.Select(static o => o.Address)),
        });
        string bytesId = context.AddEvidence(new CounterEvidence
        {
            Title = $"{Bytes(bytes)} kept alive by those objects and what only they reference",
            ExactTitle = $"{ExactBytes(bytes)} kept alive by those objects and what only they reference",
            Name = "bytes-kept-alive-by-timers",
            Value = bytes,
            Unit = CounterUnit.Bytes,
        });

        return context.CreateFinding(
            FindingRole.Cause,
            Severity.Medium,
            confidence,
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = method, EvidenceId = countId },
            ],
            subjects: [Subject.Method(method), Subject.Type(ownerType)],
            evidenceIds: [countId, bytesId, .. gapIds],
            doubt: DoubtGivenStackGaps(null, heap.UnscannedThreads.Count));
    }
}
