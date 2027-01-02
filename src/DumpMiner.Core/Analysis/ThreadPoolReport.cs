// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The thread pool of a dump, as <c>dumpminer threadpool --json</c> writes it and SOS's <c>threadpool -wi</c> prints it:
/// the runtime's counters of its workers, its threads, and the work items that wait in its queues with what each will
/// run.
/// </summary>
public sealed record ThreadPoolReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the counters and the queues were read and every runtime in the dump was opened; partial when the
    /// queues were not read, as when the dump lacks the heap, a damaged dump lost a part of them, or another runtime could
    /// not be opened; failed when no runtime could be opened, with <see cref="ReasonCode"/> saying why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>
    /// Why nothing was read (<c>no-runtime</c>), no queue (<c>heap-not-in-dump</c>), or not all of them (<c>dump-damaged</c>);
    /// null when all was read.
    /// </summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The runtime's counters; null when the pool never started a thread, or the runtime does not show them.</summary>
    public required ThreadPoolCountersView? Counters { get; init; }

    /// <summary>The pool's threads that are alive, in the order of the runtime's thread list.</summary>
    public required IReadOnlyList<ThreadPoolThreadView> Threads { get; init; }

    /// <summary>
    /// The pool's queues, the global ones first, then each worker's local queue; null when they were not read, as for
    /// .NET Framework, whose queues this version does not read, or a dump without the heap.
    /// </summary>
    public required IReadOnlyList<WorkQueueView>? Queues { get; init; }

    /// <summary>The work items in all queues; null when the queues were not read.</summary>
    public required long? QueuedWorkItems { get; init; }

    /// <summary>All queued work items grouped by what they will run, most items first; empty when the queues were not read.</summary>
    public required IReadOnlyList<WorkItemGroup> Callbacks { get; init; }

    /// <summary>The queued work items that pass the filters, in queue order; null when the queues were not read.</summary>
    public required QueuedWorkItemList? WorkItems { get; init; }

    /// <summary>What the report lacks and why.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>Reads the thread pool of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="options">Which work items to list.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="ArgumentException">A limit in <paramref name="options"/> is negative.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ThreadPoolReport Read(DumpSession session, ThreadPoolOptions options, CancellationToken cancellationToken = default) =>
        ThreadPoolSnapshot.Take(session, cancellationToken).Report(options);
}

/// <summary>Which thread pool the runtime runs.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ThreadPoolKind>))]
public enum ThreadPoolKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The thread pool written in C#, of .NET 6 and later (SOS: "Using the Portable thread pool").</summary>
    Portable,

    /// <summary>The Windows thread pool, which .NET 8 and later can use instead (SOS: "Using the Windows thread pool").</summary>
    Windows,

    /// <summary>The thread pool written in C++ inside the runtime, of .NET Framework and .NET Core before 6.</summary>
    Native,
}

/// <summary>The thread pool's counters, as the runtime keeps them and SOS's <c>threadpool</c> prints them.</summary>
public sealed record ThreadPoolCountersView
{
    /// <summary>Which thread pool the runtime runs.</summary>
    public required ThreadPoolKind Kind { get; init; }

    /// <summary>The processor use the pool last measured, in percent (SOS: CPU utilization).</summary>
    public required int CpuUtilization { get; init; }

    /// <summary>
    /// The worker threads that exist: running, idle, and retired but not ended (SOS: Workers Total). The pool counts a
    /// worker before its thread has started, so it can be more than the workers among the pool's threads.
    /// </summary>
    public required int WorkersTotal { get; init; }

    /// <summary>The worker threads running a work item (SOS: Workers Running).</summary>
    public required int WorkersRunning { get; init; }

    /// <summary>The worker threads waiting for work (SOS: Workers Idle).</summary>
    public required int WorkersIdle { get; init; }

    /// <summary>The worker threads the pool retired that have not ended yet.</summary>
    public required int WorkersRetired { get; init; }

    /// <summary>The worker threads the pool creates on demand before it adds threads slowly (SOS: Worker Min Limit).</summary>
    public required int MinThreads { get; init; }

    /// <summary>The most worker threads the pool can have (SOS: Worker Max Limit).</summary>
    public required int MaxThreads { get; init; }

    /// <summary>The threads of the Windows thread pool; null for any other pool.</summary>
    public required int? WindowsThreads { get; init; }

    /// <summary>The I/O completion port threads of the thread pool written in C++; null for any other pool.</summary>
    public required CompletionPortView? CompletionPorts { get; init; }

    /// <summary>The work requests queued in the thread pool written in C++; null for any other pool.</summary>
    public required IReadOnlyList<LegacyWorkRequestView>? WorkRequests { get; init; }
}

/// <summary>The I/O completion port threads of the thread pool written in C++, as SOS's <c>threadpool</c> prints them.</summary>
/// <param name="Total">The completion port threads (SOS: Total).</param>
/// <param name="Free">Those waiting for a completion (SOS: Free).</param>
/// <param name="MaxFree">The most that may wait before the pool retires some (SOS: MaxFree).</param>
/// <param name="CurrentLimit">The number the pool aims for now (SOS: CurrentLimit).</param>
/// <param name="MinLimit">The least the pool keeps (SOS: MinLimit).</param>
/// <param name="MaxLimit">The most the pool can have (SOS: MaxLimit).</param>
public sealed record CompletionPortView(int Total, int Free, int MaxFree, int CurrentLimit, int MinLimit, int MaxLimit);

/// <summary>A work request queued in the thread pool written in C++.</summary>
/// <param name="Function">Address of the native function it calls.</param>
/// <param name="Context">The value it passes to the function.</param>
/// <param name="IsTimerCallback">Whether it is a timer's callback.</param>
public sealed record LegacyWorkRequestView(string Function, string Context, bool IsTimerCallback);

/// <summary>A thread of the thread pool.</summary>
/// <param name="Thread">The thread.</param>
/// <param name="Role">What it does for the pool.</param>
/// <param name="Name">The name of its <c>Thread</c> object, such as <c>.NET TP Worker</c>; null when it has none.</param>
public sealed record ThreadPoolThreadView(ThreadRef Thread, ThreadPoolThreadRole Role, string? Name);

/// <summary>One of the thread pool's queues.</summary>
public sealed record WorkQueueView
{
    /// <summary>Which queue it is.</summary>
    public required WorkQueueKind Kind { get; init; }

    /// <summary>For an assignable or local queue, its index in the runtime's list of such queues; null for the other queues.</summary>
    public required int? Index { get; init; }

    /// <summary>Address of the queue object: a <c>ConcurrentQueue&lt;object&gt;</c>, or a worker's <c>WorkStealingQueue</c>.</summary>
    public required string Address { get; init; }

    /// <summary>For a local queue, the worker that owns it; null for the other queues, and when no live thread owns the queue.</summary>
    public required ThreadRef? Owner { get; init; }

    /// <summary>
    /// For a local queue whose worker has exited, the worker's managed ID: the runtime keeps the queue in its list until the
    /// finalizer of the worker's thread-local state runs, which moves the queue's items to the high priority queue. Null
    /// otherwise.
    /// </summary>
    public required int? ExitedOwner { get; init; }

    /// <summary>The work items it holds.</summary>
    public required long Count { get; init; }
}

/// <summary>The queued work items that run the same code.</summary>
public sealed record WorkItemGroup
{
    /// <summary>How the items run it.</summary>
    public required WorkItemKind Kind { get; init; }

    /// <summary>The method they will run; null when the runtime cannot name it.</summary>
    public required MethodRef? Callback { get; init; }

    /// <summary>The type of the work items when they all have one; null when they have several.</summary>
    public required string? ItemType { get; init; }

    /// <summary>The number of work items.</summary>
    public required long Count { get; init; }
}

/// <summary>Queued work items.</summary>
/// <param name="Total">Number of work items that pass the filters.</param>
/// <param name="Skip">Number of work items before <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether work items follow <see cref="Items"/>.</param>
/// <param name="Items">The work items.</param>
public sealed record QueuedWorkItemList(int Total, int Skip, bool Truncated, IReadOnlyList<QueuedWorkItemView> Items);

/// <summary>A work item that waits in one of the thread pool's queues.</summary>
public sealed record QueuedWorkItemView
{
    /// <summary>The queue that holds it.</summary>
    public required WorkQueueKind Queue { get; init; }

    /// <summary>For an assignable or local queue, its index; null for the other queues.</summary>
    public required int? QueueIndex { get; init; }

    /// <summary>For a local queue, the worker that owns it; null otherwise.</summary>
    public required ThreadRef? Owner { get; init; }

    /// <summary>For a local queue whose worker has exited, the worker's managed ID; null otherwise.</summary>
    public required int? ExitedOwner { get; init; }

    /// <summary>Address of the work item; null when its slot was still being filled when the dump was written.</summary>
    public required string? Address { get; init; }

    /// <summary>Full name of its type; null when its slot was still being filled.</summary>
    public required string? Type { get; init; }

    /// <summary>How it runs its code.</summary>
    public required WorkItemKind Kind { get; init; }

    /// <summary>The method it will run; null when the runtime cannot name it.</summary>
    public required MethodRef? Callback { get; init; }

    /// <summary>Address of the delegate it calls; null when the item runs its own code.</summary>
    public required string? Delegate { get; init; }

    /// <summary>The object the method runs on; null for a static method.</summary>
    public required ObjectRef? Target { get; init; }

    /// <summary>The state it passes to its delegate; null when it passes none, or null.</summary>
    public required ObjectRef? State { get; init; }
}

/// <summary>Which work items a <see cref="ThreadPoolReport"/> lists.</summary>
public sealed record ThreadPoolOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>Only the work items of this queue; every queue when null.</summary>
    public WorkQueueKind? Queue { get; init; }

    /// <summary>Only the work items that will run the method of this name (<c>Namespace.Type.Method</c>, as the callbacks list it); any when null.</summary>
    public string? Callback { get; init; }

    /// <summary>Number of work items to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most work items listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(ThreadPoolOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
    }
}

/// <summary>
/// The thread pool of a dump, read once, from which reports with different filters and pages are listed: an engine keeps
/// it while its dump is open.
/// </summary>
public sealed class ThreadPoolSnapshot
{
    // A damaged dump can make a queue look endless.
    private const int MaxItems = 1 << 22;

    private readonly DumpSummary _dump;
    private readonly OutcomeReason? _reason;
    private readonly ThreadPoolCountersView? _counters;
    private readonly IReadOnlyList<ThreadPoolThreadView> _threads;
    private readonly IReadOnlyList<WorkQueueView>? _queues;
    private readonly long? _queued;
    private readonly List<QueuedWorkItemView> _items;
    private readonly List<string> _notes;

    private ThreadPoolSnapshot(
        DumpSummary dump, OutcomeReason? reason, ThreadPoolCountersView? counters, IReadOnlyList<ThreadPoolThreadView> threads,
        IReadOnlyList<WorkQueueView>? queues, long? queued, List<QueuedWorkItemView> items, List<string> notes) =>
        (_dump, _reason, _counters, _threads, _queues, _queued, _items, _notes) = (dump, reason, counters, threads, queues, queued, items, notes);

    /// <summary>Reads the thread pool of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ThreadPoolSnapshot Take(DumpSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (session.Runtime is not { } runtime)
        {
            return new ThreadPoolSnapshot(dump, OutcomeReason.NoRuntime, null, [], null, null, [], []);
        }

        List<string> notes = [];
        ThreadPoolCountersView? counters = ThreadPoolCounters.Read(runtime) is { } read ? Counters(read) : null;
        if (counters is null)
        {
            notes.Add("The runtime shows no thread pool counters: the pool never started a thread, or the runtime's data access library cannot read them.");
        }

        ThreadPoolThreadView[] threads = [.. ThreadPoolThread.Read(runtime, cancellationToken).Select(static t => new ThreadPoolThreadView(ClrMapping.Thread(t.Thread), t.Role, t.Name))];

        // The queues are objects reached from statics: a dump without the heap lacks them.
        if (HeapState.Of(session.Summary).Shortfall(HeapAccess.Objects) is { } shortfall)
        {
            notes.Add("The dump does not hold the managed heap, so the thread pool's queues, which are objects on it, are not read.");
            return new ThreadPoolSnapshot(dump, shortfall, counters, threads, null, null, [], notes);
        }

        if (WorkQueues.Read(runtime, cancellationToken) is not { } queues)
        {
            notes.Add(runtime.ClrInfo.Flavor == ClrFlavor.Desktop
                ? ".NET Framework keeps the thread pool's queues in fields this version does not read, so the queued work items are not listed."
                : "The thread pool's queues are not in the fields this version knows, so the queued work items are not listed.");
            return new ThreadPoolSnapshot(dump, null, counters, threads, null, null, [], notes);
        }

        if (queues.LacksItems)
        {
            notes.Add("The dump is damaged: some of the thread pool's queues cannot be read, so there can be more work items.");
        }

        Func<ClrType, IEnumerable<TypeMethod>> methods = WorkItemCallback.AllMethods(session);
        var runtimeAsync = new RuntimeAsyncCalls(runtime, session);
        List<QueuedWorkItemView> items = [];
        foreach (QueuedWorkItem item in queues.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (items.Count == MaxItems)
            {
                notes.Add($"The queues hold more than {MaxItems:N0} work items; the first {MaxItems:N0} are listed.");
                break;
            }

            items.Add(View(item, WorkItemCallback.Of(item.Item, methods, runtimeAsync)));
        }

        WorkQueueView[] queueViews =
        [
            .. queues.Queues.Select(static q => new WorkQueueView
            {
                Kind = q.Kind,
                Index = q.Index < 0 ? null : q.Index,
                Address = Hex.Address(q.Queue.Address),
                Owner = q.Owner is { } owner ? ClrMapping.Thread(owner) : null,
                ExitedOwner = q.ExitedOwner,
                Count = q.Count,
            }),
        ];
        return new ThreadPoolSnapshot(dump, queues.LacksItems ? OutcomeReason.DumpDamaged : null, counters, threads, queueViews, queues.Count, items, notes);
    }

    /// <summary>The report of this pool with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentException">A limit in <paramref name="options"/> is negative.</exception>
    public ThreadPoolReport Report(ThreadPoolOptions options)
    {
        ThreadPoolOptions.Validate(options);
        List<QueuedWorkItemView> kept =
        [
            .. _items.Where(i => (options.Queue is not { } queue || i.Queue == queue) &&
                (options.Callback is null || string.Equals(i.Callback?.Name, options.Callback, StringComparison.Ordinal))),
        ];
        int skip = Math.Min(options.Skip, kept.Count);
        int count = options.Top == 0 ? kept.Count - skip : Math.Min(options.Top, kept.Count - skip);
        return new ThreadPoolReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = _dump,
            Status = _reason == OutcomeReason.NoRuntime ? AnalysisStatus.Failed
                : _queues is null ? AnalysisStatus.Partial
                : RetainedAnalysis.StatusOf(_dump, _reason),
            ReasonCode = _reason,
            Counters = _counters,
            Threads = _threads,
            Queues = _queues,
            QueuedWorkItems = _queued,
            Callbacks =
            [
                .. _items.GroupBy(static i => (i.Kind, Method: i.Callback?.MethodDesc ?? i.Callback?.Name, Type: i.Callback is null ? i.Type : null))
                    .Select(static g => new WorkItemGroup
                    {
                        Kind = g.Key.Kind,
                        Callback = g.First().Callback,
                        ItemType = g.Select(static i => i.Type).Distinct(StringComparer.Ordinal).Count() == 1 ? g.First().Type : null,
                        Count = g.LongCount(),
                    })
                    .OrderByDescending(static g => g.Count).ThenBy(static g => g.Callback?.Name ?? g.ItemType, StringComparer.Ordinal),
            ],
            WorkItems = _queues is null ? null : new QueuedWorkItemList(kept.Count, skip, skip + count < kept.Count, kept.GetRange(skip, count)),
            Notes = _notes,
        };
    }

    private static ThreadPoolCountersView Counters(ThreadPoolCounters counters) => new()
    {
        Kind = counters.UsingPortableThreadPool ? ThreadPoolKind.Portable : counters.UsingWindowsThreadPool ? ThreadPoolKind.Windows : ThreadPoolKind.Native,
        CpuUtilization = counters.CpuUtilization,
        WorkersTotal = counters.TotalWorkerThreads,
        WorkersRunning = counters.ActiveWorkerThreads,
        WorkersIdle = counters.IdleWorkerThreads,
        WorkersRetired = counters.RetiredWorkerThreads,
        MinThreads = counters.MinThreads,
        MaxThreads = counters.MaxThreads,
        WindowsThreads = counters.UsingWindowsThreadPool ? counters.WindowsThreadPoolThreadCount : null,
        CompletionPorts = counters.CompletionPorts is { } ports
            ? new CompletionPortView(ports.Total, ports.Free, ports.MaxFree, ports.CurrentLimit, ports.MinLimit, ports.MaxLimit)
            : null,
        WorkRequests = counters.LegacyWorkRequests?.Select(static r => new LegacyWorkRequestView(Hex.Address(r.Function), Hex.Address(r.Context), r.IsAsyncTimerCallback)).ToArray(),
    };

    private static QueuedWorkItemView View(QueuedWorkItem item, WorkItemCallback callback) => new()
    {
        Queue = item.Queue.Kind,
        QueueIndex = item.Queue.Index < 0 ? null : item.Queue.Index,
        Owner = item.Queue.Owner is { } owner ? ClrMapping.Thread(owner) : null,
        ExitedOwner = item.Queue.ExitedOwner,
        Address = item.Item.IsValid ? Hex.Address(item.Item.Address) : null,
        Type = item.Item.IsValid ? item.Item.Type?.DisplayName ?? HeapGraph.UnknownType : null,
        Kind = callback.Kind,
        Callback = callback.Called,
        Delegate = callback.Delegate.IsValid ? Hex.Address(callback.Delegate.Address) : null,
        Target = ClrMapping.Reference(callback.Target),
        State = ClrMapping.Reference(callback.State),
    };
}
