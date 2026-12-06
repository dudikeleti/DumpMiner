// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>A periodic timer in the runtime's timer queue that has not been disposed.</summary>
/// <param name="Timer">The runtime's <c>TimerQueueTimer</c>.</param>
/// <param name="Callback">The <c>TimerCallback</c> it calls.</param>
/// <param name="State">The state it passes to the callback; not valid when null.</param>
internal readonly record struct ActiveTimer(ClrObject Timer, ClrObject Callback, ClrObject State);

/// <summary>The timers in the runtime's timer queues.</summary>
/// <param name="Count">How many timers have not been disposed, periodic or not.</param>
/// <param name="Periodic">The periodic ones.</param>
/// <param name="Complete">False when a list of timers led to anything but a timer, or back to a timer already read.</param>
internal sealed record TimerQueues(int Count, IReadOnlyList<ActiveTimer> Periodic, bool Complete);

/// <summary>
/// Reads the runtime's timer queues. Every <c>System.Threading.Timer</c>, <c>System.Timers.Timer</c>,
/// <c>PeriodicTimer</c>, <c>Task.Delay</c> and <c>CancellationTokenSource</c> timeout puts a <c>TimerQueueTimer</c> in a
/// queue, which a static field references, until it is disposed or, for a timer that fires once, until it fires. .NET
/// keeps a queue per processor in <c>TimerQueue.Instances</c>, each with a list of short and of long timers; .NET
/// Framework keeps one list per application domain in <c>TimerQueue.s_queue</c>, with its fields named <c>m_</c>.
/// </summary>
internal static class ClrTimers
{
    public const string TimersTimer = "System.Timers.Timer";

    private const string QueueType = "System.Threading.TimerQueue";

    private const string TimerType = "System.Threading.TimerQueueTimer";

    // One queue per processor.
    private const int MaxQueues = 1 << 12;

    // A list longer than this is damage.
    private const int MaxTimers = 10_000_000;

    private const int CancellationInterval = 4096;

    private static readonly string[] Lists = ["_shortTimers", "_longTimers", "m_timers"];

    /// <summary>
    /// The timers that have not been disposed, from every queue of every application domain; null when the queue's
    /// fields are not the ones this version knows.
    /// </summary>
    public static TimerQueues? Read(ClrRuntime runtime, CancellationToken cancellationToken)
    {
        if (runtime.BaseClassLibrary.GetTypeByName(QueueType) is not { } queueType)
        {
            return new TimerQueues(0, [], Complete: true);
        }

        if ((queueType.GetStaticFieldByName("<Instances>k__BackingField") ?? queueType.GetStaticFieldByName("s_queue")) is not { IsObjectReference: true } field)
        {
            return null;
        }

        var walk = new Walk(cancellationToken);
        foreach (ClrAppDomain domain in runtime.AppDomains)
        {
            if (!field.IsInitialized(domain) || field.ReadObject(domain) is not { IsValid: true } instances)
            {
                continue;
            }

            IEnumerable<ClrObject>? queues = instances.IsArray ? ClrCollections.Elements(instances, MaxQueues) : [instances];
            walk.Complete &= queues is not null;
            foreach (ClrObject queue in queues ?? [])
            {
                bool known = false;
                foreach (string list in Lists)
                {
                    if (queue.Type?.GetFieldByName(list) is null)
                    {
                        continue;
                    }

                    known = true;
                    if (!walk.List(queue.ReadObjectField(list)))
                    {
                        return null;
                    }
                }

                if (!known)
                {
                    return null;
                }
            }
        }

        return new TimerQueues(walk.Count, walk.Periodic, walk.Complete);
    }

    /// <summary>
    /// The queued timers of the <c>System.Threading.Timer</c> objects that the program still references, each with that
    /// object: what code holds to change or dispose the timer. A timer that nothing references is disposed when the
    /// garbage collector finalizes it; the timers of <c>PeriodicTimer</c>, <c>Task.Delay</c> and cancellation timeouts
    /// have no such object.
    /// </summary>
    public static Dictionary<ulong, ulong> HeldTimers(HeapInstances instances, HeapGraph heap)
    {
        Dictionary<ulong, ulong> held = [];
        foreach (ClrObject timer in instances.Of(InstanceKind.ThreadingTimer))
        {
            if (heap.IsLive(timer.Address) &&
                TryReadObject(timer, "_timer", "m_timer", out ClrObject holder) && holder.IsValid &&
                TryReadObject(holder, "_timer", "m_timer", out ClrObject queued) && queued.IsValid)
            {
                held.TryAdd(queued.Address, timer.Address);
            }
        }

        return held;
    }

    /// <summary>The <c>System.Timers.Timer</c> a queued timer runs for; null for any other timer.</summary>
    public static ClrObject? TimersTimerOf(ActiveTimer timer) => ClrDelegates.Target(timer.Callback) is { Type.Name: TimersTimer } target ? target : null;

    /// <summary>The handlers of a <c>System.Timers.Timer</c>'s <c>Elapsed</c> event.</summary>
    public static IEnumerable<ClrObject> ElapsedHandlers(ClrObject timersTimer) =>
        TryReadObject(timersTimer, "_onIntervalElapsed", "onIntervalElapsed", out ClrObject elapsed) &&
        elapsed is { IsValid: true, Type: { } type } && ClrDelegates.Layout(type) is { } layout
            ? ClrDelegates.Invocations(elapsed, layout)
            : [];

    /// <summary>Reads a reference field; a null reference reads as an object that is not valid.</summary>
    private static bool TryReadObject(ClrObject obj, string name, string frameworkName, out ClrObject value)
    {
        if (Field(obj, name, frameworkName) is not { IsObjectReference: true } field)
        {
            value = default;
            return false;
        }

        value = field.ReadObject(obj.Address, interior: false);
        return true;
    }

    private static ClrInstanceField? Field(ClrObject obj, string name, string frameworkName) =>
        obj.Type?.GetFieldByName(name) ?? obj.Type?.GetFieldByName(frameworkName);

    /// <summary>The timers read so far, over every list of every queue.</summary>
    private sealed class Walk(CancellationToken cancellationToken)
    {
        private readonly HashSet<ulong> _visited = [];

        public List<ActiveTimer> Periodic { get; } = [];

        public int Count { get; private set; }

        public bool Complete { get; set; } = true;

        /// <summary>
        /// Adds the timers of one list that are not canceled; false when a timer lacks a field this version reads. A list
        /// that leads to anything but a timer, back to a timer already read, or past <see cref="MaxTimers"/> timers ends
        /// there and leaves the walk incomplete.
        /// </summary>
        public bool List(ClrObject timer)
        {
            while (timer.Address != 0)
            {
                if (timer.Type?.Name != TimerType || !_visited.Add(timer.Address) || _visited.Count > MaxTimers)
                {
                    Complete = false;
                    return true;
                }

                if (_visited.Count % CancellationInterval == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (Field(timer, "_canceled", "m_canceled") is not { IsObjectReference: false } canceled ||
                    Field(timer, "_period", "m_period") is not { IsObjectReference: false } period ||
                    !TryReadObject(timer, "_timerCallback", "m_timerCallback", out ClrObject callback) ||
                    !TryReadObject(timer, "_state", "m_state", out ClrObject state) ||
                    !TryReadObject(timer, "_next", "m_next", out ClrObject next))
                {
                    return false;
                }

                if (!canceled.Read<bool>(timer.Address, interior: false) && callback.IsValid)
                {
                    Count++;

                    // 0 and uint.MaxValue (Timeout.Infinite) mean the timer fires once.
                    if (period.Read<uint>(timer.Address, interior: false) is not (0 or uint.MaxValue))
                    {
                        Periodic.Add(new ActiveTimer(timer, callback, state));
                    }
                }

                timer = next;
            }

            return true;
        }
    }
}
