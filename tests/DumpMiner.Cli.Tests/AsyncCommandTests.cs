// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// Runs <c>threadpool</c>, <c>timers</c> and <c>async</c> on corpus dumps whose scenarios say what each must find;
/// skipped when there is no corpus.
/// </summary>
public sealed class AsyncCommandTests
{
    // The sync-over-async scenario takes its dump once this many workers block.
    private const int MinimumBlocked = 8;

    [Theory]
    [InlineData("sync-over-async.net10.0")]
    [InlineData("sync-over-async.net11.0")]
    public void The_pool_lists_the_requests_that_wait_and_the_workers_that_block_on_them(string corpusCase)
    {
        string dump = CorpusDump(corpusCase);
        ThreadPoolReport pool = Read(AnalysisJsonContext.Default.ThreadPoolReport, "threadpool", dump, "--top", "5");

        ThreadPoolCountersView counters = Assert.IsType<ThreadPoolCountersView>(pool.Counters);
        Assert.Equal((ThreadPoolKind.Portable, 0), (counters.Kind, counters.WorkersIdle));
        Assert.Equal(counters.WorkersTotal, pool.Threads.Count(t => t.Role == ThreadPoolThreadRole.Worker));
        WorkItemGroup group = Assert.Single(pool.Callbacks);
        Assert.Equal((WorkItemKind.Callback, pool.QueuedWorkItems), (group.Kind, group.Count));
        Assert.StartsWith("DumpMiner.Corpus.Scenarios.SyncOverAsyncScenario+", group.Callback!.Name, StringComparison.Ordinal);

        // A page of five, and the rest after it; a filter keeps the items that run the method.
        QueuedWorkItemList page = Assert.IsType<QueuedWorkItemList>(pool.WorkItems);
        Assert.Equal((5, true, (int)pool.QueuedWorkItems!), (page.Items.Count, page.Truncated, page.Total));
        ThreadPoolReport rest = Read(AnalysisJsonContext.Default.ThreadPoolReport, "threadpool", dump, "--skip", "5", "--top", "0", "--queue", "global", "--callback", group.Callback.Name);
        Assert.Equal(page.Total - 5, rest.WorkItems!.Items.Count);
        Assert.Empty(Read(AnalysisJsonContext.Default.ThreadPoolReport, "threadpool", dump, "--queue", "local").WorkItems!.Items);

        // Each worker that blocks waits until its quote's task completes: a chain ends at the event of the thread that
        // waits. The pool keeps adding workers while the dump is written, so one can have taken a request and not blocked
        // yet: every worker whose stack waits on the task's event has its wait, and every wait is a worker's.
        AsyncReport calls = Read(AnalysisJsonContext.Default.AsyncReport, "async", dump);
        AsyncFrame[] waits = [.. calls.Chains!.Items.SelectMany(c => c.Frames).Where(f => f.Kind == AsyncFrameKind.BlockingWait)];
        HashSet<int> workers = [.. pool.Threads.Where(t => t.Role == ThreadPoolThreadRole.Worker).Select(t => t.Thread.ManagedThreadId)];
        HashSet<int> waiting = [.. waits.Select(w => w.WaitingThread!.ManagedThreadId)];
        HashSet<int> blocked =
        [
            .. Read(AnalysisJsonContext.Default.ThreadReport, "threads", dump).Groups
                .Where(g => g.Frames.Any(f => f.Name == "System.Threading.ManualResetEventSlim.Wait"))
                .SelectMany(g => g.Threads)
                .Select(t => t.ManagedThreadId)
                .Where(workers.Contains),
        ];
        Assert.Equal(waits.Length, waiting.Count);
        Assert.InRange(blocked.Count, MinimumBlocked, counters.WorkersRunning);
        Assert.Subset(waiting, blocked);
        Assert.Subset(workers, waiting);
    }

    [Theory]
    [InlineData("timer-leak.net10.0")]
    [InlineData("timer-leak.net11.0")]
    public void Timers_are_grouped_by_what_they_call_and_a_timers_timer_by_its_handler(string corpusCase)
    {
        string dump = CorpusDump(corpusCase);
        TimerReport timers = Read(AnalysisJsonContext.Default.TimerReport, "timers", dump, "--top", "0");

        Assert.Equal((timers.Count, timers.Count), (timers.Periodic, timers.Timers!.Total));
        Assert.Equal(timers.Count, timers.Callbacks.Sum(g => g.Count));
        TimerGroup refresh = Assert.Single(timers.Callbacks, g => g.Kind == TimerKind.Timer);
        Assert.Equal(("DumpMiner.Corpus.Scenarios.Monitoring.PriceWatcher.Refresh", 60_000L), (refresh.Callback!.Name, refresh.Period));
        Assert.All(timers.Callbacks.Where(g => g.Kind == TimerKind.TimersTimer), g => Assert.StartsWith("DumpMiner.Corpus.Scenarios.Monitoring.", g.Callback!.Name, StringComparison.Ordinal));
        Assert.All(timers.Timers.Items.Where(t => t.Kind == TimerKind.TimersTimer), t =>
        {
            Assert.Equal(("System.Timers.Timer.MyTimerCallback", "System.Timers.Timer"), (t.Callback!.Name, t.Target!.Type));
            Assert.NotEmpty(t.ElapsedHandlers!);
        });

        TimerReport handlers = Read(AnalysisJsonContext.Default.TimerReport, "timers", dump, "--kind", "timers-timer", "--top", "0");
        Assert.Equal(timers.Callbacks.Where(g => g.Kind == TimerKind.TimersTimer).Sum(g => g.Count), handlers.Timers!.Total);
    }

    [Theory]
    [InlineData("async-hang.net10.0")]
    [InlineData("async-hang.net11.0")]
    public void Chains_are_listed_longest_first_and_a_method_or_an_address_finds_its_chain(string corpusCase)
    {
        string dump = CorpusDump(corpusCase);
        AsyncReport calls = Read(AnalysisJsonContext.Default.AsyncReport, "async", dump, "--top", "3", "--frames", "4");

        AsyncChain[] chains = [.. calls.Chains!.Items];
        Assert.Equal(3, chains.Length);
        Assert.True(chains[0].FrameCount >= chains[1].FrameCount && chains[1].FrameCount >= chains[2].FrameCount);
        Assert.All(chains, c => Assert.True(c.Frames.Count == Math.Min(4, c.FrameCount)));
        Assert.Equal(calls.Counts.StateMachines, calls.Methods.Sum(m => m.Count));

        // Each state machine frame awaits the frame it continues.
        AsyncFrame machine = chains[0].Frames.First(f => f.Kind == AsyncFrameKind.StateMachine);
        Assert.Equal(chains[0].Frames[0].Address, machine.Awaits!.Address);
        Assert.Equal((AsyncTaskStatus.WaitingForActivation, 0), (machine.Status, machine.State));
        Assert.Contains(TaskStateBit.WaitingForActivation, machine.Flags);

        AsyncMethodGroup method = calls.Methods[^1];
        AsyncReport ofMethod = Read(AnalysisJsonContext.Default.AsyncReport, "async", dump, "--method", method.Method, "--top", "0", "--frames", "0");
        Assert.All(ofMethod.Chains!.Items, c => Assert.Contains(c.Frames, f => f.Method == method.Method));
        Assert.Equal(method.Count, ofMethod.Chains.Items.SelectMany(c => c.Frames).Count(f => f.Method == method.Method && !f.Repeated));

        AsyncReport atAddress = Read(AnalysisJsonContext.Default.AsyncReport, "async", dump, "--address", machine.Address);
        Assert.Equal(chains[0].Number, Assert.Single(atAddress.Chains!.Items).Number);
    }

    [Fact]
    public void An_address_that_is_not_hexadecimal_is_a_usage_error()
    {
        var (exitCode, _, error) = Run("async", CorpusDump("async-hang.net10.0"), "--address", "12ab");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Contains("0x followed by", error, StringComparison.Ordinal);
    }

    private static T Read<T>(JsonTypeInfo<T> type, params string[] args)
    {
        var (exitCode, json, error) = Run([.. args, "--json", "--offline"]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, type)!;
    }
}
