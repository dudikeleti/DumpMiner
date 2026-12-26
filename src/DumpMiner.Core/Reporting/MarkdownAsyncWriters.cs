// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a thread pool report as Markdown, for people: the counters, what the queued work items run, then one page of them.</summary>
public static class MarkdownThreadPoolWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(ThreadPoolReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        HeapListHeader.Write("Thread pool", report.Dump, report.Status, report.ReasonCode, writer);
        if (report.Counters is { } counters)
        {
            writer.WriteLine(string.Create(Invariant,
                $"- Workers: {counters.WorkersTotal:N0} ({counters.WorkersRunning:N0} running, {counters.WorkersIdle:N0} idle{(counters.WorkersRetired > 0 ? $", {counters.WorkersRetired:N0} retired" : string.Empty)}), limits {counters.MinThreads:N0} to {counters.MaxThreads:N0}, {Words(counters.Kind)} thread pool"));
            writer.WriteLine(string.Create(Invariant, $"- CPU utilization: {counters.CpuUtilization}%"));
            if (counters.CompletionPorts is { } ports)
            {
                writer.WriteLine(string.Create(Invariant,
                    $"- I/O completion threads: {ports.Total:N0} ({ports.Free:N0} free, at most {ports.MaxFree:N0} free); limit {ports.CurrentLimit:N0}, from {ports.MinLimit:N0} to {ports.MaxLimit:N0}"));
            }
        }

        if (report.QueuedWorkItems is { } queued)
        {
            writer.WriteLine(string.Create(Invariant, $"- Queued work items: {queued:N0}"));
        }

        foreach (string note in report.Notes)
        {
            writer.WriteLine($"- {Escape(note)}");
        }

        if (report.Callbacks.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## What the queued work items run");
            writer.WriteLine();
            writer.WriteLine("| Work items | Runs | How | Item type |");
            writer.WriteLine("| --- | --- | --- | --- |");
            foreach (WorkItemGroup group in report.Callbacks)
            {
                writer.WriteLine(string.Create(Invariant, $"| {group.Count:N0} | {Escape(group.Callback?.Name ?? "unknown")} | {Words(group.Kind)} | {Escape(group.ItemType ?? "several")} |"));
            }
        }

        if (report.Threads.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## Threads");
            writer.WriteLine();
            writer.WriteLine("| Thread | Role | Name |");
            writer.WriteLine("| --- | --- | --- |");
            foreach (ThreadPoolThreadView thread in report.Threads)
            {
                writer.WriteLine($"| {MarkdownReportWriter.Thread(thread.Thread)} | {Words(thread.Role)} | {Escape(thread.Name ?? string.Empty)} |");
            }
        }

        if (report.Queues is { Count: > 0 } queues)
        {
            writer.WriteLine();
            writer.WriteLine("## Queues");
            writer.WriteLine();
            writer.WriteLine("| Queue | Address | Owner | Work items |");
            writer.WriteLine("| --- | --- | --- | --- |");
            foreach (WorkQueueView queue in queues)
            {
                writer.WriteLine(string.Create(Invariant,
                    $"| {Queue(queue.Kind, queue.Index)} | {queue.Address} | {OwnerOf(queue)} | {queue.Count:N0} |"));
            }
        }

        if (report.WorkItems is { } items)
        {
            writer.WriteLine();
            writer.WriteLine("## Work items");
            writer.WriteLine();
            writer.WriteLine(HeapListHeader.Listed(items.Skip, items.Items.Count, items.Total, "work items", "No work item passes the filters."));
            if (items.Items.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine("| Address | Type | Queue | Runs | Target | State |");
                writer.WriteLine("| --- | --- | --- | --- | --- | --- |");
                foreach (QueuedWorkItemView item in items.Items)
                {
                    writer.WriteLine(
                        $"| {item.Address ?? "being queued"} | {Escape(item.Type ?? string.Empty)} | {Queue(item.Queue, item.QueueIndex)} | {Escape(item.Callback?.Name ?? "unknown")} | {Object(item.Target)} | {Object(item.State)} |");
                }
            }
        }

        HeapListHeader.WriteFooter(report.Tool, report.SchemaVersion, writer);
    }

    // A worker that exited keeps its queue listed until the finalizer of its thread-local state runs.
    private static string OwnerOf(WorkQueueView queue) =>
        queue.Owner is { } owner ? MarkdownReportWriter.Thread(owner)
        : queue.ExitedOwner is { } exited ? string.Create(Invariant, $"{exited} (exited)")
        : string.Empty;

    private static string Queue(WorkQueueKind kind, int? index) => index is { } i ? string.Create(Invariant, $"{Words(kind)} {i}") : Words(kind);

    internal static string Object(ObjectRef? obj) => obj is { } o ? $"{o.Address} ({Escape(o.Type)})" : string.Empty;
}

/// <summary>Writes a timer report as Markdown, for people: the timers by what they call, then one page of them.</summary>
public static class MarkdownTimerWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(TimerReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        HeapListHeader.Write("Timers", report.Dump, report.Status, report.ReasonCode, writer);
        if (report.Timers is not { } timers)
        {
            return;
        }

        writer.WriteLine(string.Create(Invariant, $"- Timers: {report.Count:N0} ({report.Periodic:N0} periodic) in {report.Queues.Count:N0} of the runtime's timer queues"));
        foreach (string note in report.Notes)
        {
            writer.WriteLine($"- {Escape(note)}");
        }

        if (report.Callbacks.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## What the timers call");
            writer.WriteLine();
            writer.WriteLine("| Timers | Periodic | Every | Kind | Calls |");
            writer.WriteLine("| --- | --- | --- | --- | --- |");
            foreach (TimerGroup group in report.Callbacks)
            {
                writer.WriteLine(string.Create(Invariant,
                    $"| {group.Count:N0} | {group.Periodic:N0} | {(group.Period is { } period ? $"{period:N0} ms" : string.Empty)} | {Words(group.Kind)} | {Escape(group.Callback?.Name ?? "unknown")} |"));
            }
        }

        writer.WriteLine();
        writer.WriteLine("## Timers");
        writer.WriteLine();
        writer.WriteLine(HeapListHeader.Listed(timers.Skip, timers.Items.Count, timers.Total, "timers", "No timer passes the filters."));
        if (timers.Items.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("| Timer | Kind | Queue | Due in | Every | Calls | State |");
            writer.WriteLine("| --- | --- | --- | --- | --- | --- | --- |");
            foreach (TimerView timer in timers.Items)
            {
                writer.WriteLine(string.Create(Invariant,
                    $"| {timer.Address} | {Words(timer.Kind)} | {timer.Queue} ({Words(timer.List)}) | {timer.DueTime:N0} ms | {(timer.Period is { } period ? $"{period:N0} ms" : "once")} | {Escape(TimerSnapshot.Called(timer)?.Name ?? "unknown")} | {MarkdownThreadPoolWriter.Object(timer.State)} |"));
            }
        }

        HeapListHeader.WriteFooter(report.Tool, report.SchemaVersion, writer);
    }
}

/// <summary>Writes an async call report as Markdown, for people: the async methods with calls in progress, then one page of chains.</summary>
public static class MarkdownAsyncWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(AsyncReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        HeapListHeader.Write("Async calls", report.Dump, report.Status, report.ReasonCode, writer);
        if (report.Chains is not { } chains)
        {
            return;
        }

        AsyncCounts counts = report.Counts;
        string suspended = counts.RuntimeAsyncMethods is { } methods and > 0
            ? string.Create(Invariant, $"; {counts.RuntimeAsyncTasks:N0} calls that runtime async runs, with {methods:N0} async methods suspended in them")
            : string.Empty;
        writer.WriteLine(string.Create(Invariant,
            $"- Tasks not completed: {counts.Tasks:N0} ({counts.Live:N0} live), of them {counts.StateMachines:N0} async method calls with a state machine{suspended}"));
        writer.WriteLine(string.Create(Invariant, $"- Chains: {counts.Chains:N0} with an async method call, {counts.TaskOnlyChains:N0} of tasks only"));
        foreach (string note in report.Notes)
        {
            writer.WriteLine($"- {Escape(note)}");
        }

        if (report.Methods.Count > 0)
        {
            bool judged = report.Methods.Any(static m => m.Waits is not null);
            writer.WriteLine();
            writer.WriteLine("## Async methods in progress");
            writer.WriteLine();
            if (judged)
            {
                writer.WriteLine(
                    "Can go on counts the live calls by what the checks of rule DM0010 find: hung, nothing but calls that wait reaches what they wait for, calls await each other in a circle, or the application's start waits for them and they for it; "
                    + "unheld lock, a SemaphoreSlim used as a lock that nothing that can run holds; only static fields, a source many calls share that only "
                    + "the program's static fields reach; not checked, a wait the checks do not follow, such as a timer or Task.WhenAny, or one of .NET's methods "
                    + "alone; can end, code that does not wait reaches what they wait for.");
                writer.WriteLine();
            }

            writer.WriteLine(judged ? "| Calls | Live | Method | States | Can go on |" : "| Calls | Live | Method | States |");
            writer.WriteLine(judged ? "| --- | --- | --- | --- | --- |" : "| --- | --- | --- | --- |");
            foreach (AsyncMethodGroup method in report.Methods)
            {
                string states = string.Join(", ", method.States.Select(s => string.Create(Invariant, $"{s.State}: {s.Count:N0}")));
                string waits = judged ? $" {(method.Waits is { } byVerdict ? WaitCounts(byVerdict) : string.Empty)} |" : string.Empty;
                writer.WriteLine(string.Create(Invariant, $"| {method.Count:N0} | {method.Live:N0} | {Escape(method.Method)} | {states} |{waits}"));
            }
        }

        writer.WriteLine();
        writer.WriteLine("## Chains");
        writer.WriteLine();
        writer.WriteLine(HeapListHeader.Listed(chains.Skip, chains.Items.Count, chains.Total, "chains", "No chain passes the filters."));
        foreach (AsyncChain chain in chains.Items)
        {
            writer.WriteLine();
            string root = chain.Root is { } r ? $"rooted by {MarkdownRetainedWriter.RootName(r.Kind, r.Name)}" : chain.Rooted ? "rooted" : "garbage: no root reaches it";
            writer.WriteLine(string.Create(Invariant, $"### Chain {chain.Number}, {chain.FrameCount:N0} frames, {root}"));
            writer.WriteLine();
            if (chain.Wait is { } wait)
            {
                writer.WriteLine(Wait(wait));
                writer.WriteLine();
            }

            foreach (AsyncFrame frame in chain.Frames)
            {
                string what = frame switch
                {
                    { StateMachineType: { } machine } => $"{Escape(machine)}, state {frame.State?.ToString(Invariant) ?? "unknown"}",
                    { Kind: AsyncFrameKind.RuntimeAsyncMethod } => $"{Escape(frame.Method ?? "a method with no name")} (runtime async), state {frame.State?.ToString(Invariant) ?? "unknown"}",
                    { Kind: AsyncFrameKind.RuntimeAsync, Method: { } outermost } => $"{Escape(frame.Type)} of {Escape(outermost)}",
                    { Kind: AsyncFrameKind.BlockingWait } => $"{Escape(frame.Type)}: {(frame.WaitingThread is { } thread ? $"thread {MarkdownReportWriter.Thread(thread)}" : "a thread")} blocks until the task above completes",
                    { Method: { } method } => $"{Escape(frame.Type)} running {Escape(method)}",
                    _ => Escape(frame.Type),
                };
                string status = frame.Status is { } s ? $", {Words(s)}" : string.Empty;
                string awaits = frame.Awaits is { } awaited ? $", awaits {awaited.Address} ({Escape(awaited.Type)})" : string.Empty;
                string again = frame.Repeated ? ", listed above" : string.Empty;
                string goesOn = frame.Wait is { } verdict ? $", {Words(verdict)}" : string.Empty;
                writer.WriteLine($"{new string(' ', 2 * Math.Min(frame.Depth, 20))}- {frame.Address} {what}{status}{awaits}{goesOn}{again}{(frame.Live ? string.Empty : ", garbage")}");
            }

            if (chain.Frames.Count < chain.FrameCount)
            {
                writer.WriteLine(string.Create(Invariant, $"- and {chain.FrameCount - chain.Frames.Count:N0} more frames"));
            }
        }

        HeapListHeader.WriteFooter(report.Tool, report.SchemaVersion, writer);
    }

    // The verdicts a method's calls have, gravest first, leaving out those no call has.
    private static string WaitCounts(AsyncWaitCounts counts)
    {
        (AsyncWaitVerdict Verdict, int Count)[] all =
        [
            (AsyncWaitVerdict.Hung, counts.Hung), (AsyncWaitVerdict.UnheldLock, counts.UnheldLock), (AsyncWaitVerdict.UnreadChannel, counts.UnreadChannel), (AsyncWaitVerdict.OnlyStaticFields, counts.OnlyStaticFields),
            (AsyncWaitVerdict.NotChecked, counts.NotChecked), (AsyncWaitVerdict.CanEnd, counts.CanEnd),
        ];
        return string.Join(", ", all.Where(static c => c.Count > 0).Select(static c => string.Create(Invariant, $"{Words(c.Verdict)} {c.Count:N0}")));
    }

    // What a chain waits for, whether code can still complete it, and what reaches it.
    private static string Wait(AsyncChainWait wait)
    {
        string what = wait.Kind switch
        {
            AsyncWaitKind.CompletionSource => "the task of a TaskCompletionSource",
            AsyncWaitKind.Semaphore => "a SemaphoreSlim",
            AsyncWaitKind.NeverStarted => "a task that was never started",
            AsyncWaitKind.ValueTaskSource => "the source of a ValueTask",
            _ => "a task",
        };
        string from = wait.ReachedFrom is { } r ? MarkdownRetainedWriter.RootName(r.Kind, r.Name) : "a weak or dependent handle, or an object that waits for its finalizer,";
        string holder = wait.Field is { } f ? Escape(f) : "a field";
        return wait.Verdict switch
        {
            AsyncWaitVerdict.Hung when wait.Kind == AsyncWaitKind.Circle => "Waits for itself: hung, its calls await each other in a circle, so none can complete.",
            AsyncWaitVerdict.Hung when wait.Kind == AsyncWaitKind.ApplicationStart => "Waits for the application to have started: hung, the host signals that only once these calls have returned.",
            AsyncWaitVerdict.Hung => $"Waits for {what}: hung, nothing but calls that wait reaches it, so no code can complete it.",
            AsyncWaitVerdict.UnheldLock => $"Waits for {what}: unheld lock, {holder} keeps it as a lock, and no call or thread that can still run holds it.",
            AsyncWaitVerdict.UnreadChannel => $"Waits to write to {(wait.Field is { } channel ? $"the channel {Escape(channel)}" : "a channel")}: unread channel, it is full, and no async call, thread or timer that can still run reads it.",
            AsyncWaitVerdict.OnlyStaticFields => wait.ReachedFrom is { } field
                ? $"Waits for {what}: only static fields, {MarkdownRetainedWriter.RootName(field.Kind, field.Name)} is all that reaches it besides calls that wait; it ends only if code that reads that field completes it."
                : $"Waits for {what}: only static fields, the program's static fields are all that reach it besides calls that wait; it ends only if code that reads them completes it.",
            AsyncWaitVerdict.NotChecked when wait.Kind == AsyncWaitKind.ValueTaskSource =>
                $"Waits for {what}: not checked, nothing but calls that wait reaches it, but its type does not say whether it completed.",
            AsyncWaitVerdict.NotChecked => $"Waits for {what}: not checked, the code that releases {holder} could not be read.",
            _ => $"Waits for {what}: can end, {from} reaches it, so code that does not wait can still complete it.",
        };
    }
}
