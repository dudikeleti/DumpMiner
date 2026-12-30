// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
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

        // The pool counts a worker, then makes its thread and starts it, and can do so while the dump is written.
        ThreadReport threads = Read(AnalysisJsonContext.Default.ThreadReport, "threads", dump);
        int starting = threads.ThreadList.Count(t => t.StateFlags?.Contains(ThreadStateBit.Unstarted) == true);
        Assert.InRange(counters.WorkersTotal - starting - pool.Threads.Count(t => t.Role == ThreadPoolThreadRole.Worker), 0, 1);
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
            .. threads.Groups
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
        Assert.Equal(calls.Counts.StateMachines + calls.Counts.RuntimeAsyncMethods, calls.Methods.Sum(m => m.Count));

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

    // The verdicts are the checks of DM0010 for every call: the calls the rule reports of a method are those that async
    // says wait forever, on a lock nothing holds, on a full channel nothing reads or on a source only static fields reach,
    // and async finds such calls only where the rule finds some. It finds more methods: the rule names only the first of the program's on each chain, while
    // their callers wait as long. The trap and the dump of pending requests have none.
    [Theory]
    [InlineData("async-hang.net10.0")]
    [InlineData("async-hang.net11.0")]
    [InlineData("async-hang.net11.0-runtime-async")]
    [InlineData("async-waits.net10.0")]
    [InlineData("async-waits.net11.0")]
    [InlineData("async-waits.net11.0-runtime-async")]
    [InlineData("async-static-gate.net10.0")]
    [InlineData("async-static-gate.net11.0")]
    [InlineData("async-static-gate.net11.0-runtime-async")]
    [InlineData("async-lock-leak.net10.0")]
    [InlineData("async-lock-leak.net11.0")]
    [InlineData("async-lock-leak.net11.0-runtime-async")]
    [InlineData("async-busy-locks.net10.0")]
    [InlineData("async-busy-locks.net11.0")]
    [InlineData("async-busy-locks.net11.0-runtime-async")]
    [InlineData("awaiting-requests.net10.0")]
    [InlineData("awaiting-requests.net11.0")]
    [InlineData("awaiting-requests.net11.0-runtime-async")]
    [InlineData("async-dropped-feeds.net10.0")]
    [InlineData("async-dropped-feeds.net11.0")]
    [InlineData("async-dropped-feeds.net11.0-runtime-async")]
    [InlineData("async-live-feeds.net10.0")]
    [InlineData("async-live-feeds.net11.0")]
    [InlineData("async-live-feeds.net11.0-runtime-async")]
    [InlineData("async-method-shapes.net10.0")]
    [InlineData("async-method-shapes.net11.0")]
    [InlineData("async-method-shapes.net11.0-runtime-async")]
    [InlineData("async-composed-waits.net10.0")]
    [InlineData("async-composed-waits.net11.0")]
    [InlineData("async-composed-waits.net11.0-runtime-async")]
    [InlineData("async-forwarded-calls.net10.0")]
    [InlineData("async-forwarded-calls.net11.0")]
    [InlineData("async-forwarded-calls.net11.0-runtime-async")]
    [InlineData("async-full-channels.net10.0")]
    [InlineData("async-full-channels.net11.0")]
    [InlineData("async-full-channels.net11.0-runtime-async")]
    [InlineData("aspnetcore-dead-worker.net10.0")]
    [InlineData("aspnetcore-dead-worker.net11.0")]
    [InlineData("aspnetcore-dead-worker.net11.0-runtime-async")]
    public void A_call_waits_forever_where_rule_DM0010_finds_it_does(string corpusCase)
    {
        string dump = CorpusDump(corpusCase);
        AsyncReport calls = Read(AnalysisJsonContext.Default.AsyncReport, "async", dump, "--top", "1");
        Finding[] findings = [.. Read(AnalysisJsonContext.Default.AnalysisReport, "analyze", dump, "--rule", "DM0010").Findings.Where(f => f.RuleId == "DM0010")];

        Assert.All(calls.Methods, m => Assert.Equal(m.Live, Sum(m.Waits!)));
        Dictionary<string, int> stuck = calls.Methods.Where(m => Stuck(m.Waits!) > 0).ToDictionary(m => m.Method, m => Stuck(m.Waits!), StringComparer.Ordinal);
        Dictionary<string, int> reported = findings
            .GroupBy(f => f.Message.Arguments[1].Text, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(f => Calls(f.Message.Arguments[0].Text)), StringComparer.Ordinal);
        Assert.All(reported, r => Assert.Equal((r.Key, r.Value), (r.Key, stuck.GetValueOrDefault(r.Key))));
        Assert.Equal(findings.Length == 0, stuck.Count == 0);

        string scenario = corpusCase[..corpusCase.IndexOf('.', StringComparison.Ordinal)];
        if (scenario is "async-hang" or "async-dropped-feeds" or "async-method-shapes" or "async-composed-waits" or "async-forwarded-calls" or "async-full-channels" or "aspnetcore-dead-worker")
        {
            Assert.NotEmpty(findings);
        }
        else if (scenario is "async-waits" or "async-live-feeds" or "awaiting-requests")
        {
            Assert.Empty(stuck);
        }

        static int Sum(AsyncWaitCounts w) => Stuck(w) + w.NotChecked + w.CanEnd;
        static int Stuck(AsyncWaitCounts w) => w.Hung + w.UnheldLock + w.UnreadChannel + w.OnlyStaticFields;
        static int Calls(string count) => int.Parse(count.Split(' ')[0], NumberStyles.AllowThousands, CultureInfo.InvariantCulture);
    }

    // Calls that await each other in a circle: no task starts their chain, so it starts at one of the calls, comes last, and
    // closes with the frame that it starts with. All that await a call of the circle are in the chain, and hang with it.
    [Theory]
    [InlineData("async-circles.net10.0")]
    [InlineData("async-circles.net11.0")]
    [InlineData("async-circles.net11.0-runtime-async")]
    public void Calls_that_await_each_other_are_one_chain_that_closes(string corpusCase)
    {
        const string Assortment = "DumpMiner.Corpus.Scenarios.Assortment.";
        AsyncReport calls = Read(AnalysisJsonContext.Default.AsyncReport, "async", CorpusDump(corpusCase), "--top", "0", "--frames", "0");

        AsyncChain[] circles = [.. calls.Chains!.Items.Where(c => c.Wait?.Kind == AsyncWaitKind.Circle).OrderBy(c => c.Number)];
        Assert.Equal(7, circles.Length);
        Assert.All(calls.Chains.Items.Except(circles), c => Assert.True(c.Number < circles[0].Number, $"Chain {c.Number} comes after a circle."));
        Assert.All(circles, c =>
        {
            Assert.Equal((AsyncWaitVerdict.Hung, (PathRoot?)null), (c.Wait!.Verdict, c.Wait.ReachedFrom));
            Assert.NotNull(c.Frames[0].Method);
            Assert.Equal(c.Frames[0].Address, Assert.Single(c.Frames, f => f.Repeated).Address);
        });

        string[] expected =
        [
            "Bundle.PriceAsync, Bundle.PriceOfPartAsync",
            "CategoryTree.DescribeAsync, CategoryTree.LoadAsync", "CategoryTree.DescribeAsync, CategoryTree.LoadAsync",
            "ProductImages.DrawAsync", "ProductImages.DrawAsync", "ProductImages.DrawAsync",
            "StockFeed.ReadAsync, StockFeed.StopAsync",
        ];
        Assert.Equal(expected, circles.Select(c => string.Join(", ", c.Frames.Select(f => f.Method).OfType<string>()
            .Where(m => m.StartsWith(Assortment, StringComparison.Ordinal)).Select(m => m[Assortment.Length..]).Distinct().Order(StringComparer.Ordinal))).Order(StringComparer.Ordinal));
        Assert.Equal(7, circles.SelectMany(c => c.Frames).Count(f => f.Kind is AsyncFrameKind.StateMachine or AsyncFrameKind.RuntimeAsyncMethod && f.Method == Assortment + "CategoryTree.DescribeAsync"));
    }

    // Calls that the start of a host waits for, and that wait for the host to have started: they hang, and so does what waits
    // for the start. One whose source other code of the service reaches can end, and Task.WhenAny is not followed.
    [Theory]
    [InlineData("host-start-wait.net10.0")]
    [InlineData("host-start-wait.net11.0")]
    [InlineData("host-start-wait.net11.0-runtime-async")]
    public void Calls_that_keep_their_host_from_starting_wait_for_the_start(string corpusCase)
    {
        const string Office = "DumpMiner.Corpus.Scenarios.TicketOffice.";
        AsyncReport calls = Read(AnalysisJsonContext.Default.AsyncReport, "async", CorpusDump(corpusCase), "--top", "0", "--frames", "0");

        AsyncChain[] starts = [.. calls.Chains!.Items.Where(c => c.Wait?.Kind == AsyncWaitKind.ApplicationStart)];
        Assert.All(starts, c => Assert.Equal((AsyncWaitVerdict.Hung, null, null), (c.Wait!.Verdict, c.Wait.ReachedFrom, c.Wait.Field)));
        Assert.Equal(
            ["PosterCache.StartAsync", "SeatMapWarmUp.StartAsync"],
            starts.Select(c => c.Frames.Select(f => f.Method).Last(m => m?.StartsWith(Office, StringComparison.Ordinal) == true)![Office.Length..]).Order(StringComparer.Ordinal));
        Assert.All(starts, c => Assert.Contains(c.Frames, f => f.Method == "Microsoft.Extensions.Hosting.Internal.Host.StartAsync"));

        AsyncWaitCounts Of(string method) => Assert.Single(calls.Methods, m => m.Method == Office + method).Waits!;
        Assert.Equal((1, 2), (Of("ApplicationStart.WhenStartedAsync").Hung, Of("ApplicationStart.WhenStartedAsync").CanEnd));
        Assert.Equal(1, Of("PriceBoard.StartAsync").NotChecked);
        Assert.All(["DoorScanner.StartAsync", "BoxOffice.StartAsync", "NewsTicker.ExecuteAsync", "MobileShop.StartAsync"], m => Assert.Equal((m, 1), (m, Of(m).CanEnd)));
    }

    // A chain that starts at a hung task says so and names no root that could complete it; --wait lists only the chains
    // with a call of that verdict, and every chain with one.
    [Theory]
    [InlineData("async-hang.net10.0")]
    [InlineData("async-hang.net11.0")]
    [InlineData("async-hang.net11.0-runtime-async")]
    public void Wait_lists_the_chains_of_calls_that_wait_forever(string corpusCase)
    {
        string dump = CorpusDump(corpusCase);
        AsyncReport all = Read(AnalysisJsonContext.Default.AsyncReport, "async", dump, "--top", "0", "--frames", "0");
        AsyncReport hung = Read(AnalysisJsonContext.Default.AsyncReport, "async", dump, "--top", "0", "--frames", "0", "--wait", "hung");

        int[] expected = [.. all.Chains!.Items.Where(c => c.Frames.Any(f => f.Wait == AsyncWaitVerdict.Hung)).Select(c => c.Number).Order()];
        Assert.NotEmpty(expected);
        Assert.Equal(expected, hung.Chains!.Items.Select(c => c.Number).Order());
        Assert.All(hung.Chains.Items.Where(c => c.Wait is not null), c => Assert.Equal((AsyncWaitVerdict.Hung, (PathRoot?)null), (c.Wait!.Verdict, c.Wait.ReachedFrom)));
        Assert.All(all.Chains.Items.Where(c => c.Wait?.Verdict == AsyncWaitVerdict.CanEnd), c => Assert.NotNull(c.Wait!.ReachedFrom));

        var (exitCode, _, error) = Run("async", dump, "--wait", "stuck");
        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Contains("hung", error, StringComparison.Ordinal);
    }

    // The same program, run once with state machines and once by .NET 11's runtime async, waits alike: as many calls of each
    // of its methods, with the same verdicts, in as many chains. Where each call blocks a thread of the pool, the pool adds
    // threads until the dump is taken, so the calls are counted only up to the number the scenario waits for.
    [Theory]
    [InlineData("async-busy-locks", PooledMethod)]
    [InlineData("async-composed-waits")]
    [InlineData("async-dropped-feeds")]
    [InlineData("async-forwarded-calls")]
    [InlineData("async-full-channels")]
    [InlineData("async-circles")]
    [InlineData("async-hang")]
    [InlineData("async-live-feeds")]
    [InlineData("async-lock-leak")]
    [InlineData("async-method-shapes")]
    [InlineData("async-static-gate")]
    [InlineData("async-waits")]
    [InlineData("awaiting-requests")]
    [InlineData("aspnetcore-dead-worker")]
    [InlineData("host-start-wait")]
    [InlineData("aspnetcore-slow-dependency")]
    [InlineData("efcore-captive-context")]
    [InlineData("http-client-per-request-plain")]
    [InlineData("sync-over-async", null, 8)]
    [InlineData("sync-over-async-result", null, 8)]
    public void A_program_waits_alike_with_state_machines_and_runtime_async(string scenario, string? onlyRuntimeAsync = null, int countedUpTo = int.MaxValue)
    {
        AsyncReport machines = Read(AnalysisJsonContext.Default.AsyncReport, "async", CorpusDump($"{scenario}.net11.0"), "--top", "0", "--frames", "0");
        AsyncReport runtime = Read(AnalysisJsonContext.Default.AsyncReport, "async", CorpusDump($"{scenario}.net11.0-runtime-async"), "--top", "0", "--frames", "0");

        // A box of the pooled ValueTask builder is no task, so with state machines its method is not counted; runtime
        // async uses no builder.
        Assert.Contains(runtime.Methods, m => onlyRuntimeAsync is null || m.Method == onlyRuntimeAsync);
        Dictionary<string, (int, int, AsyncWaitCounts?)> expected = OfTheProgram(machines);
        Assert.NotEmpty(expected);
        Dictionary<string, (int, int, AsyncWaitCounts?)> actual = OfTheProgram(runtime).Where(m => m.Key != onlyRuntimeAsync).ToDictionary();

        // Only the methods that differ: of the whole lists, a failure would show the first five.
        Assert.Equal(expected.Except(actual), actual.Except(expected));
        Assert.Equal(ChainsOfTheProgram(machines) + (onlyRuntimeAsync is null ? 0 : 1), ChainsOfTheProgram(runtime));

        // The program's async methods have no state machine in the second form, but for the iterators and async void.
        Assert.Contains(runtime.Methods, HasNoStateMachine);
        Assert.DoesNotContain(machines.Methods, HasNoStateMachine);
        Assert.DoesNotContain(runtime.Notes, n => n.Contains("no name", StringComparison.Ordinal));

        static bool HasNoStateMachine(AsyncMethodGroup m) => m.StateMachineType.Length == 0 && m.Method.StartsWith(Program, StringComparison.Ordinal);

        static int ChainsOfTheProgram(AsyncReport report) => report.Chains!.Items.Count(c => c.Frames.Any(f => f.Method?.StartsWith(Program, StringComparison.Ordinal) == true));

        // With state machines, a method of a generic type has a row for each set of type arguments.
        Dictionary<string, (int, int, AsyncWaitCounts?)> OfTheProgram(AsyncReport report) =>
            report.Methods.Where(m => m.Method.StartsWith(Program, StringComparison.Ordinal))
                .GroupBy(m => m.Method, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => (Sum(g, m => m.Count), Sum(g, m => m.Live), Waits(g)), StringComparer.Ordinal);

        AsyncWaitCounts? Waits(IEnumerable<AsyncMethodGroup> rows) => rows.Any(m => m.Waits is null) ? null : new(
            Sum(rows, m => m.Waits!.Hung), Sum(rows, m => m.Waits!.UnheldLock), Sum(rows, m => m.Waits!.OnlyStaticFields), Sum(rows, m => m.Waits!.NotChecked), Sum(rows, m => m.Waits!.CanEnd), Sum(rows, m => m.Waits!.UnreadChannel));

        int Sum(IEnumerable<AsyncMethodGroup> rows, Func<AsyncMethodGroup, int> count) => Math.Min(rows.Sum(count), countedUpTo);
    }

    private const string Program = "DumpMiner.";
    private const string PooledMethod = "DumpMiner.Corpus.Scenarios.Backoffice.GeneralLedger.RecalculateAsync";

    // 48 requests of an ASP.NET Core app wait for a slow service: each is one chain, from the read of the service's socket
    // through HttpClient, the program's methods and MVC to the server's connection, all of .NET 11's libraries by runtime
    // async, and something that does not wait reaches the socket, so none is stuck.
    [Theory]
    [InlineData("net11.0")]
    [InlineData("net11.0-runtime-async")]
    public void Each_request_is_one_chain_from_the_socket_to_the_server_and_can_go_on(string framework)
    {
        const string Action = "DumpMiner.Corpus.Scenarios.Storefront.OrdersController.GetAvailabilityAsync";
        AsyncReport calls = Read(AnalysisJsonContext.Default.AsyncReport, "async", CorpusDump($"aspnetcore-slow-dependency.{framework}"), "--method", Action, "--top", "0", "--frames", "0");

        AsyncMethodGroup group = Assert.Single(calls.Methods, m => m.Method == Action);
        Assert.Equal((48, 48, new AsyncWaitCounts(0, 0, 0, 0, 48)), (group.Count, group.Live, group.Waits));
        Assert.Equal(48, calls.Chains!.Items.Count);
        string[] through =
        [
            "System.Net.Http.HttpConnection.SendAsync",
            "System.Net.Http.HttpClient.<SendAsync>g__Core|83_0",
            "DumpMiner.Corpus.Scenarios.Storefront.InventoryClient.GetStockAsync",
            Action,
            "Microsoft.AspNetCore.Server.Kestrel.Core.Internal.Http.HttpProtocol.ProcessRequestsAsync",
        ];
        Assert.All(calls.Chains.Items, chain =>
        {
            Assert.Equal((AsyncWaitKind.ValueTaskSource, AsyncWaitVerdict.CanEnd), (chain.Wait?.Kind, chain.Wait?.Verdict));
            AsyncFrame first = chain.Frames[0];
            Assert.Equal((AsyncFrameKind.RuntimeAsyncContinuation, "System.Net.Sockets.Socket+AwaitableSocketAsyncEventArgs"), (first.Kind, first.Awaits?.Type));
            string?[] methods = [.. chain.Frames.Where(f => f.Wait is not null).Select(f => f.Method)];
            Assert.Equal(through, methods.Where(m => through.Contains(m, StringComparer.Ordinal)));
            Assert.All(chain.Frames.Where(f => f.Wait is not null), f => Assert.Equal(AsyncWaitVerdict.CanEnd, f.Wait));

            // Every method of a runtime-async call, then the call's task, which carries the name of the outermost.
            for (int i = 1; i < chain.Frames.Count; i++)
            {
                if (chain.Frames[i - 1].Kind == AsyncFrameKind.RuntimeAsyncMethod && chain.Frames[i].Kind == AsyncFrameKind.RuntimeAsync)
                {
                    Assert.Equal(chain.Frames[i - 1].Method, chain.Frames[i].Method);
                }
            }
        });
    }

    // What the calls of the trap wait for can still be completed, whatever they read: a channel, a socket, a pipe, a
    // timer that ticks or a source of the program's own.
    [Theory]
    [InlineData("net10.0")]
    [InlineData("net11.0")]
    [InlineData("net11.0-runtime-async")]
    public void Calls_that_wait_for_the_source_of_a_ValueTask_can_go_on_while_something_reaches_it(string framework)
    {
        string dump = CorpusDump($"async-live-feeds.{framework}");
        AsyncReport calls = Read(AnalysisJsonContext.Default.AsyncReport, "async", dump, "--top", "0");

        using JsonDocument labels = JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(dump)!, "labels.json")));
        Dictionary<string, int> expected = labels.RootElement.GetProperty("facts").GetProperty("canEnd").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32(), StringComparer.Ordinal);
        Assert.NotEmpty(expected);
        Assert.All(expected, e => Assert.Equal(new AsyncWaitCounts(0, 0, 0, 0, e.Value), Assert.Single(calls.Methods, m => m.Method == e.Key).Waits));
        Assert.All(calls.Chains!.Items.Where(c => c.Wait?.Kind == AsyncWaitKind.ValueTaskSource), c => Assert.NotNull(c.Wait!.ReachedFrom));
        Assert.Equal(expected.Values.Sum(), calls.Chains.Items.Count(c => c.Wait?.Kind == AsyncWaitKind.ValueTaskSource));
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
