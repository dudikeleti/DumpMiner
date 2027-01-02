// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>A timer in one of the runtime's timer queues that has not been disposed.</summary>
/// <param name="Timer">The runtime's <c>TimerQueueTimer</c>.</param>
/// <param name="Callback">The <c>TimerCallback</c> it calls.</param>
/// <param name="State">The state it passes to the callback; not valid when null.</param>
/// <param name="Queue">The position of its queue in <c>TimerQueue.Instances</c>, one queue per processor; 0 on .NET Framework, which has one.</param>
/// <param name="QueueObject">Its <c>TimerQueue</c>.</param>
/// <param name="List">The queue's list that holds it: <c>_shortTimers</c>, <c>_longTimers</c>, or .NET Framework's <c>m_timers</c>.</param>
/// <param name="DueTime">
/// Milliseconds from <paramref name="StartTicks"/> to when it fires next (<c>_dueTime</c>), as SOS's <c>timerinfo</c>
/// prints it after <c>@</c>.
/// </param>
/// <param name="Period">Milliseconds between firings (<c>_period</c>); 0 or <see cref="uint.MaxValue"/> when it fires once.</param>
/// <param name="StartTicks">The queue's tick count, in milliseconds, when its due time was last set (<c>_startTicks</c>); null on .NET Framework.</param>
internal readonly record struct ActiveTimer(
    ClrObject Timer, ClrObject Callback, ClrObject State, int Queue, ClrObject QueueObject, string List, uint DueTime, uint Period, long? StartTicks)
{
    /// <summary>Whether it fires again after it fires: its period is neither 0 nor <c>Timeout.Infinite</c>.</summary>
    public bool IsPeriodic => Period is not (0 or uint.MaxValue);
}

/// <summary>The timers in the runtime's timer queues.</summary>
/// <param name="Timers">The timers that have not been disposed, periodic or not, queue by queue and list by list.</param>
/// <param name="Complete">False when a list of timers led to anything but a timer, or back to a timer already read.</param>
internal sealed record TimerQueues(IReadOnlyList<ActiveTimer> Timers, bool Complete)
{
    /// <summary>How many timers have not been disposed, periodic or not.</summary>
    public int Count => Timers.Count;

    /// <summary>The periodic ones.</summary>
    public IEnumerable<ActiveTimer> Periodic => Timers.Where(static t => t.IsPeriodic);
}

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

    public const string PeriodicTimerState = "System.Threading.PeriodicTimer+State";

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
    /// fields are not the ones this version knows, or the dump lacks the record of the runtime's own library.
    /// </summary>
    public static TimerQueues? Read(ClrRuntime runtime, CancellationToken cancellationToken)
    {
        if (runtime.CoreLibrary is not { } library)
        {
            return null;
        }

        if (library.GetTypeByName(QueueType) is not { } queueType)
        {
            return new TimerQueues([], Complete: !FieldRecords.LacksTypes(library));
        }

        if ((queueType.GetStaticFieldByName("<Instances>k__BackingField") ?? queueType.GetStaticFieldByName("s_queue")) is not { IsObjectReference: true } field)
        {
            return null;
        }

        var walk = new Walk(cancellationToken);
        foreach (ClrAppDomain domain in runtime.AppDomains)
        {
            if (!field.IsInitialized(domain) || field.ReadObject(domain) is not { IsNull: false } instances)
            {
                continue;
            }

            if (!instances.IsValid)
            {
                walk.Complete = false;
                continue;
            }

            IReadOnlyList<ClrObject>? queues = instances.IsArray ? Queues(instances) : [instances];
            walk.Complete &= queues is not null;
            for (int index = 0; index < (queues?.Count ?? 0); index++)
            {
                ClrObject queue = queues![index];
                if (!queue.IsValid)
                {
                    walk.Complete &= queue.IsNull;
                    continue;
                }

                bool known = false;
                foreach (string list in Lists)
                {
                    if (queue.Type?.GetFieldByName(list) is null)
                    {
                        continue;
                    }

                    known = true;
                    if (!walk.List(queue.ReadObjectField(list), index, queue, list))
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

        return new TimerQueues(walk.Timers, walk.Complete);
    }

    /// <summary>The queues of <c>TimerQueue.Instances</c>, at their positions, one per processor; null when it is not an array of references.</summary>
    private static IReadOnlyList<ClrObject>? Queues(ClrObject instances)
    {
        if (instances.AsArray() is not { Rank: 1 } array || array.Type.ComponentType?.IsObjectReference != true)
        {
            return null;
        }

        return [.. Enumerable.Range(0, Math.Min(array.Length, MaxQueues)).Select(array.GetObjectValue)];
    }

    /// <summary>
    /// The queued timers of the heap's <c>System.Threading.Timer</c> and <c>TimeProvider</c> timer objects, each with that
    /// object: what code holds to change or dispose the timer. It can be garbage: a <c>System.Threading.Timer</c> that
    /// nothing references is disposed when the garbage collector finalizes it. A timer of <c>TimeProvider</c> is not, and
    /// runs on without its object. The timers of <c>PeriodicTimer</c>, <c>Task.Delay</c> and cancellation timeouts have
    /// no such object.
    /// </summary>
    public static Dictionary<ulong, ClrObject> Holders(HeapInstances instances)
    {
        Dictionary<ulong, ClrObject> holders = [];
        foreach (ClrObject timer in instances.Of(InstanceKind.ThreadingTimer))
        {
            if (TryReadObject(timer, "_timer", "m_timer", out ClrObject holder) && holder.IsValid &&
                TryReadObject(holder, "_timer", "m_timer", out ClrObject queued) && queued.IsValid)
            {
                holders.TryAdd(queued.Address, timer);
            }
        }

        foreach (ClrObject timer in instances.Of(InstanceKind.TimeProviderTimer))
        {
            if (timer.TryReadObjectField("_timer", out ClrObject queued) && queued.IsValid)
            {
                holders.TryAdd(queued.Address, timer);
            }
        }

        return holders;
    }

    /// <summary>The <c>System.Timers.Timer</c> a queued timer runs for; null for any other timer.</summary>
    public static ClrObject? TimersTimerOf(ActiveTimer timer) => ClrDelegates.Target(timer.Callback) is { Type.DisplayName: TimersTimer } target ? target : null;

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

        public List<ActiveTimer> Timers { get; } = [];

        public bool Complete { get; set; } = true;

        /// <summary>
        /// Adds the timers of one list that are not canceled; false when a timer lacks a field this version reads. A list
        /// that leads to anything but a timer, back to a timer already read, or past <see cref="MaxTimers"/> timers ends
        /// there and leaves the walk incomplete.
        /// </summary>
        public bool List(ClrObject timer, int queueIndex, ClrObject queue, string list)
        {
            while (timer.Address != 0)
            {
                if (timer.Type?.DisplayName != TimerType || !_visited.Add(timer.Address) || _visited.Count > MaxTimers)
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
                    Field(timer, "_dueTime", "m_dueTime") is not { IsObjectReference: false } dueTime ||
                    !TryReadObject(timer, "_timerCallback", "m_timerCallback", out ClrObject callback) ||
                    !TryReadObject(timer, "_state", "m_state", out ClrObject state) ||
                    !TryReadObject(timer, "_next", "m_next", out ClrObject next))
                {
                    return false;
                }

                if (!canceled.Read<bool>(timer.Address, interior: false) && callback.IsValid)
                {
                    long? startTicks = timer.Type?.GetFieldByName("_startTicks") is { ElementType: ClrElementType.Int64 } start ? start.Read<long>(timer.Address, interior: false) : null;
                    Timers.Add(new ActiveTimer(
                        timer, callback, state, queueIndex, queue, list, dueTime.Read<uint>(timer.Address, interior: false), period.Read<uint>(timer.Address, interior: false), startTicks));
                }

                timer = next;
            }

            return true;
        }
    }
}
