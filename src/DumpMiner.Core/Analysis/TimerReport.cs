// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The timers of a dump, as <c>dumpminer timers --json</c> writes it and SOS's <c>timerinfo</c> prints them: every timer
/// in the runtime's timer queues that has not been disposed, with when it fires, how often, and what it calls.
/// </summary>
public sealed record TimerReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the timer queues were read whole and every runtime in the dump was opened; partial when a list of
    /// timers was damaged or another runtime could not be opened; failed when they were not read, with
    /// <see cref="ReasonCode"/> saying why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the queues were not read, such as <c>heap-not-in-dump</c>; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The timers that have not been disposed.</summary>
    public required int Count { get; init; }

    /// <summary>Those of them that fire again after they fire.</summary>
    public required int Periodic { get; init; }

    /// <summary>The runtime's timer queues that hold timers, one per processor on .NET, with how many timers each list holds.</summary>
    public required IReadOnlyList<TimerQueueView> Queues { get; init; }

    /// <summary>The timers grouped by what they are and what they call, most timers first.</summary>
    public required IReadOnlyList<TimerGroup> Callbacks { get; init; }

    /// <summary>The timers that pass the filters, queue by queue and list by list; null when the queues were not read.</summary>
    public required TimerList? Timers { get; init; }

    /// <summary>What the report lacks and why.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>Reads the timer queues of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">Which timers to list.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="ArgumentException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static TimerReport Read(DumpSession session, TimerOptions options, CancellationToken cancellationToken = default) =>
        TimerSnapshot.Take(session, cancellationToken).Report(options);
}

/// <summary>What a timer is, told by what it calls and the state it passes.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<TimerKind>))]
public enum TimerKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Calls a <c>TimerCallback</c>: a <c>System.Threading.Timer</c>, or a library that uses the runtime's timer queue directly.</summary>
    Timer,

    /// <summary>The timer of a <c>System.Timers.Timer</c>, which raises its <c>Elapsed</c> event.</summary>
    TimersTimer,

    /// <summary>The timer of a <c>PeriodicTimer</c>, which completes its <c>WaitForNextTickAsync</c>.</summary>
    PeriodicTimer,

    /// <summary>The timer of <c>Task.Delay</c>, which completes the delay's task once.</summary>
    TaskDelay,

    /// <summary>The timeout of a <c>CancellationTokenSource</c>, from <c>CancelAfter</c> or its constructor, which cancels it once.</summary>
    CancelAfter,
}

/// <summary>The list of a timer queue that holds a timer.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<TimerListKind>))]
public enum TimerListKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The list of timers due within a short time, which the queue checks on each tick (<c>_shortTimers</c>; SOS: (S)).</summary>
    ShortTimers,

    /// <summary>The list of the other timers, which the queue checks less often (<c>_longTimers</c>; SOS: (L)).</summary>
    LongTimers,

    /// <summary>The only list of a .NET Framework timer queue (<c>m_timers</c>).</summary>
    AllTimers,
}

/// <summary>A timer queue of the runtime.</summary>
/// <param name="Index">Its position in <c>TimerQueue.Instances</c>, one queue per processor; 0 on .NET Framework, which has one.</param>
/// <param name="Address">Address of the <c>TimerQueue</c>.</param>
/// <param name="ShortTimers">The timers in its short list.</param>
/// <param name="LongTimers">The timers in its long list, or in .NET Framework's only list.</param>
public sealed record TimerQueueView(int Index, string Address, int ShortTimers, int LongTimers);

/// <summary>The timers of one kind that call the same method.</summary>
public sealed record TimerGroup
{
    /// <summary>What the timers are.</summary>
    public required TimerKind Kind { get; init; }

    /// <summary>
    /// The method they call; for a <c>System.Timers.Timer</c>, the first handler of its <c>Elapsed</c> event, null when it
    /// has none; null when the runtime cannot name it.
    /// </summary>
    public required MethodRef? Callback { get; init; }

    /// <summary>The number of timers.</summary>
    public required int Count { get; init; }

    /// <summary>Those that fire again after they fire.</summary>
    public required int Periodic { get; init; }

    /// <summary>Milliseconds between firings when all the periodic ones share it; null otherwise.</summary>
    public required long? Period { get; init; }
}

/// <summary>Timers.</summary>
/// <param name="Total">Number of timers that pass the filters.</param>
/// <param name="Skip">Number of timers before <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether timers follow <see cref="Items"/>.</param>
/// <param name="Items">The timers.</param>
public sealed record TimerList(int Total, int Skip, bool Truncated, IReadOnlyList<TimerView> Items);

/// <summary>A timer in one of the runtime's timer queues, as SOS's <c>timerinfo</c> prints it, and more.</summary>
public sealed record TimerView
{
    /// <summary>Address of the runtime's <c>TimerQueueTimer</c>.</summary>
    public required string Address { get; init; }

    /// <summary>What the timer is.</summary>
    public required TimerKind Kind { get; init; }

    /// <summary>The position of its queue in <c>TimerQueue.Instances</c>.</summary>
    public required int Queue { get; init; }

    /// <summary>The list of the queue that holds it.</summary>
    public required TimerListKind List { get; init; }

    /// <summary>
    /// Milliseconds from when its due time was last set to when it fires next (<c>_dueTime</c>), as SOS prints it after
    /// <c>@</c>: the first due time until it fires, then its period.
    /// </summary>
    public required long DueTime { get; init; }

    /// <summary>Milliseconds between firings (<c>_period</c>); null when it fires once (SOS: every ------ ms).</summary>
    public required long? Period { get; init; }

    /// <summary>The queue's tick count, in milliseconds, when its due time was last set (<c>_startTicks</c>); null on .NET Framework.</summary>
    public required long? StartTicks { get; init; }

    /// <summary>The method it calls; null when the runtime cannot name it.</summary>
    public required MethodRef? Callback { get; init; }

    /// <summary>Address of the <c>TimerCallback</c> delegate it calls.</summary>
    public required string Delegate { get; init; }

    /// <summary>The object the callback runs on; null for a static method.</summary>
    public required ObjectRef? Target { get; init; }

    /// <summary>The state it passes to the callback; null when it passes null.</summary>
    public required ObjectRef? State { get; init; }

    /// <summary>For a <c>System.Timers.Timer</c>, the handlers of its <c>Elapsed</c> event, in the order it calls them; null for any other timer.</summary>
    public required IReadOnlyList<MethodRef>? ElapsedHandlers { get; init; }
}

/// <summary>Which timers a <see cref="TimerReport"/> lists.</summary>
public sealed record TimerOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>Only timers of this kind; every kind when null.</summary>
    public TimerKind? Kind { get; init; }

    /// <summary>Only timers that call the method of this name (<c>Namespace.Type.Method</c>, as the callbacks list it); any when null.</summary>
    public string? Callback { get; init; }

    /// <summary>Number of timers to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most timers listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(TimerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
    }
}

/// <summary>
/// The timers of a dump, read once, from which reports with different filters and pages are listed: an engine keeps it
/// while its dump is open.
/// </summary>
public sealed class TimerSnapshot
{
    private readonly DumpSummary _dump;
    private readonly OutcomeReason? _reason;
    private readonly bool _complete;
    private readonly List<TimerView> _timers;
    private readonly IReadOnlyList<TimerQueueView> _queues;
    private readonly List<string> _notes;

    private TimerSnapshot(DumpSummary dump, OutcomeReason? reason, bool complete, List<TimerView> timers, IReadOnlyList<TimerQueueView> queues, List<string> notes) =>
        (_dump, _reason, _complete, _timers, _queues, _notes) = (dump, reason, complete, timers, queues, notes);

    /// <summary>Reads the timer queues of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static TimerSnapshot Take(DumpSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };

        // The queues and their timers are objects on the heap.
        if (RetainedAnalysis.Shortfall(session) is { } shortfall)
        {
            return new TimerSnapshot(dump, shortfall, false, [], [], []);
        }

        ClrRuntime runtime = session.Runtime!;
        List<string> notes = [];
        if (ClrTimers.Read(runtime, cancellationToken) is not { } queues)
        {
            notes.Add("The runtime's timer queues are not in the fields this version knows, or cannot be read, so no timer is listed.");
            return new TimerSnapshot(dump, null, false, [], [], notes);
        }

        if (!queues.Complete)
        {
            notes.Add("Some timers can be missing: the dump is damaged. It lacks the runtime's timer queues, or a list of timers led to something other than a timer or back to one already read; the timers before that point are listed.");
        }

        Func<ClrType, IEnumerable<TypeMethod>> methods = WorkItemCallback.AllMethods(session);
        List<TimerView> timers = [];
        foreach (ActiveTimer timer in queues.Timers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            timers.Add(View(timer, WorkItemCallback.OfDelegate(timer.Callback, timer.State, methods)));
        }

        TimerQueueView[] queueViews =
        [
            .. queues.Timers.GroupBy(static t => (t.Queue, t.QueueObject.Address)).OrderBy(static g => g.Key.Queue)
                .Select(static g => new TimerQueueView(g.Key.Queue, Hex.Address(g.Key.Address), g.Count(static t => ListKind(t.List) == TimerListKind.ShortTimers), g.Count(static t => ListKind(t.List) != TimerListKind.ShortTimers))),
        ];
        return new TimerSnapshot(dump, null, queues.Complete, timers, queueViews, notes);
    }

    /// <summary>The report of these timers with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentException">A limit in <paramref name="options"/> is negative.</exception>
    public TimerReport Report(TimerOptions options)
    {
        TimerOptions.Validate(options);
        List<TimerView> kept =
        [
            .. _timers.Where(t => (options.Kind is not { } kind || t.Kind == kind) &&
                (options.Callback is null || string.Equals(Called(t)?.Name, options.Callback, StringComparison.Ordinal))),
        ];
        int skip = Math.Min(options.Skip, kept.Count);
        int count = options.Top == 0 ? kept.Count - skip : Math.Min(options.Top, kept.Count - skip);
        bool read = _reason is null;
        return new TimerReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = _dump,
            Status = !read ? AnalysisStatus.Failed : !_complete ? AnalysisStatus.Partial : RetainedAnalysis.StatusOf(_dump, measured: true),
            ReasonCode = _reason,
            Count = _timers.Count,
            Periodic = _timers.Count(static t => t.Period is not null),
            Queues = _queues,
            Callbacks =
            [
                .. _timers.GroupBy(static t => (t.Kind, Called(t)?.MethodDesc ?? Called(t)?.Name))
                    .Select(static g => new TimerGroup
                    {
                        Kind = g.Key.Kind,
                        Callback = Called(g.First()),
                        Count = g.Count(),
                        Periodic = g.Count(static t => t.Period is not null),
                        Period = g.Where(static t => t.Period is not null).Select(static t => t.Period).Distinct().ToList() is [var only] ? only : null,
                    })
                    .OrderByDescending(static g => g.Count).ThenBy(static g => g.Callback?.Name, StringComparer.Ordinal),
            ],
            Timers = read ? new TimerList(kept.Count, skip, skip + count < kept.Count, kept.GetRange(skip, count)) : null,
            Notes = _notes,
        };
    }

    /// <summary>
    /// The method a timer stands for: what it calls, or for a <c>System.Timers.Timer</c>, whose callback is its own, the
    /// first handler of its <c>Elapsed</c> event.
    /// </summary>
    internal static MethodRef? Called(TimerView timer) => timer.ElapsedHandlers is { } handlers ? handlers.Count > 0 ? handlers[0] : null : timer.Callback;

    private static TimerView View(ActiveTimer timer, WorkItemCallback callback)
    {
        TimerKind kind = KindOf(callback.Target, timer.State);
        return new TimerView
        {
            Address = Hex.Address(timer.Timer.Address),
            Kind = kind,
            Queue = timer.Queue,
            List = ListKind(timer.List),
            DueTime = timer.DueTime,
            Period = timer.IsPeriodic ? timer.Period : null,
            StartTicks = timer.StartTicks,
            Callback = callback.Called,
            Delegate = Hex.Address(timer.Callback.Address),
            Target = ClrMapping.Reference(callback.Target),
            State = ClrMapping.Reference(timer.State),
            ElapsedHandlers = kind == TimerKind.TimersTimer
                ? [.. ClrTimers.ElapsedHandlers(callback.Target).Select(ClrDelegates.Method).OfType<ClrMethod>().Select(ClrMapping.Method)]
                : null,
        };
    }

    private static TimerKind KindOf(ClrObject target, ClrObject state) => (target.Type?.DisplayName, state.Type) switch
    {
        (ClrTimers.TimersTimer, _) => TimerKind.TimersTimer,
        (_, { DisplayName: ClrTimers.PeriodicTimerState }) => TimerKind.PeriodicTimer,
        (_, { DisplayName: { } name }) when name.StartsWith("System.Threading.Tasks.Task+DelayPromise", StringComparison.Ordinal) => TimerKind.TaskDelay,
        (_, { } type) when ClrMapping.IsOrDerivesFrom(type, "System.Threading.CancellationTokenSource") => TimerKind.CancelAfter,
        _ => TimerKind.Timer,
    };

    private static TimerListKind ListKind(string list) => list switch
    {
        "_shortTimers" => TimerListKind.ShortTimers,
        "_longTimers" => TimerListKind.LongTimers,
        _ => TimerListKind.AllTimers,
    };
}
