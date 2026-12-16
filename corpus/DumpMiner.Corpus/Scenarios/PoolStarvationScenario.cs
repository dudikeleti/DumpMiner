// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Dispatch;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Thread-pool work items hold their threads in calls that do not tell the pool they block, so it adds threads only as
/// slowly as it does when it starves, and work waits in its queue.
/// </summary>
internal sealed class PoolStarvationScenario(string name, string title, string description, Func<JsonObject> arrange) : Scenario
{
    private const int WorkItems = 64;

    // Two reservations hold their threads in the mixed pool; plans run on all the others.
    private const int MixedBlocked = 2;

    private const string Namespace = "DumpMiner.Corpus.Scenarios.Dispatch.";

    private readonly Func<JsonObject> _arrange = arrange;

    public static PoolStarvationScenario Sleeping { get; } = new(
        "sleeping-pool",
        "Thread-pool work items that sleep between polls while work queues up",
        "64 bookings are queued to the thread pool, and each runs CarrierBookings.AwaitConfirmation, which polls the " +
        "carrier in a loop of Thread.Sleep(250) instead of awaiting Task.Delay. A sleeping thread does not tell the pool " +
        "that it blocks, as a task wait does, so above its minimum, which the process fixes at 4, the pool adds a thread " +
        "only every half second or so, and each new thread starts to sleep too: the thread pool is starved, with no idle " +
        "thread and bookings queued.",
        ArrangeSleeping);

    public static PoolStarvationScenario BlockingIo { get; } = new(
        "blocking-io-pool",
        "Thread-pool work items blocked in synchronous socket and pipe reads while work queues up",
        "64 work items are queued to the thread pool: every fourth runs ScannerFeed.ReadScan, which reads a barcode " +
        "from an anonymous pipe that the scanner's driver never writes, and the others run StockReservations.Reserve, " +
        "which sends a request to a warehouse service on the loopback interface and reads the reply with " +
        "NetworkStream.Read. The service accepts the connections but never answers. Each read holds its pool thread " +
        "in the operating system's read call, which the pool does not see as blocking: the thread pool is starved.",
        ArrangeBlockingIo);

    public static PoolStarvationScenario Mixed { get; } = new(
        "mixed-pool",
        "A thread pool whose threads compute or block in socket reads, while work queues up",
        "Two reservations of blocking-io-pool hold pool threads in NetworkStream.Read, and 62 route plans queued after " +
        "them compute in RoutePlanner.Plan until the process ends. The pool adds threads for the plans as it starves, so " +
        "fewer than half of its threads are blocked, the others run code, none is idle, and plans wait in its queue.",
        ArrangeMixed);

    public override string Name { get; } = name;

    public override string Title { get; } = title;

    public override string Description { get; } = description;

    public override string Problem => "thread-pool-starvation";

    // The pool's minimum is the number of processors unless set. A fixed one makes the pool go past it alike on any
    // machine, a few threads after it starts, so it starves within the time a scenario has.
    public override IReadOnlyDictionary<string, string> ProcessEnvironment { get; } = new Dictionary<string, string>
    {
        ["DOTNET_ThreadPool_ForceMinWorkerThreads"] = "4",
    };

    // The mixed pool's plans also keep processors busy for as long as the process lives.
    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        new(Problem, [.. facts["blockingMethods"]!.AsArray().Select(m => Subject.Method(m!.GetValue<string>()))]),
        .. facts["runningMethod"] is { } running ? [new ExpectedFinding("high-cpu", [Subject.Method(running.GetValue<string>())])] : (ExpectedFinding[])[],
    ];

    public override JsonObject Arrange(ScenarioContext context) => _arrange();

    private static JsonObject ArrangeSleeping()
    {
        for (int i = 0; i < WorkItems; i++)
        {
            ThreadPool.QueueUserWorkItem(CarrierBookings.AwaitConfirmation, i);
        }

        WaitUntilStarved(() => CarrierBookings.Polling, "bookings poll");
        return new JsonObject
        {
            ["blockingMethods"] = new JsonArray(Namespace + "CarrierBookings.AwaitConfirmation"),
            ["queuedWorkItems"] = WorkItems,
            ["minimumBlockedThreads"] = CarrierBookings.Polling,
            ["minimumThreads"] = MinimumThreads(),
        };
    }

    private static JsonObject ArrangeBlockingIo()
    {
        var warehouse = new MuteWarehouse();
        for (int i = 0; i < WorkItems; i++)
        {
            if (i % 4 == 0)
            {
                ThreadPool.QueueUserWorkItem(ScannerFeed.ReadScan, ScannerFeed.Open());
            }
            else
            {
                ThreadPool.QueueUserWorkItem(StockReservations.Reserve, warehouse.EndPoint);
            }
        }

        WaitUntilStarved(() => ScannerFeed.Waiting + StockReservations.Waiting, "reads wait");
        ScenarioContext.WaitUntil(() => ScannerFeed.Waiting > 0 && StockReservations.Waiting > 0, "a pipe read and a socket read wait");
        return new JsonObject
        {
            ["blockingMethods"] = new JsonArray(Namespace + "StockReservations.Reserve", Namespace + "ScannerFeed.ReadScan"),
            ["queuedWorkItems"] = WorkItems,
            ["minimumBlockedThreads"] = ScannerFeed.Waiting + StockReservations.Waiting,
            ["minimumThreads"] = MinimumThreads(),
        };
    }

    private static JsonObject ArrangeMixed()
    {
        var warehouse = new MuteWarehouse();
        for (int i = 0; i < MixedBlocked; i++)
        {
            ThreadPool.QueueUserWorkItem(StockReservations.Reserve, warehouse.EndPoint);
        }

        for (int i = MixedBlocked; i < WorkItems; i++)
        {
            ThreadPool.QueueUserWorkItem(RoutePlanner.Plan, i);
        }

        // More plans run than reservations block, so fewer than half of the pool's threads are blocked, and the pool has
        // gone past its minimum, so it adds threads only as it starves.
        int minimum = MinimumThreads();
        ScenarioContext.WaitUntil(
            () => StockReservations.Waiting == MixedBlocked && RoutePlanner.Planning > MixedBlocked &&
                MixedBlocked + RoutePlanner.Planning > minimum && ThreadPool.PendingWorkItemCount > 0,
            "the reservations wait, more plans run than the pool's minimum leaves room for, and plans are queued");
        return new JsonObject
        {
            ["blockingMethods"] = new JsonArray(Namespace + "StockReservations.Reserve"),
            ["blockedThreads"] = MixedBlocked,
            ["runningMethod"] = Namespace + "RoutePlanner.Plan",
            ["minimumRunningThreads"] = RoutePlanner.Planning,
            ["queuedWorkItems"] = WorkItems,
            ["minimumThreads"] = minimum,
        };
    }

    /// <summary>
    /// Waits until the pool, past the minimum number of threads it starts without delay, has added two threads because
    /// work starved, each of which holds its thread too, and work still waits in its queue.
    /// </summary>
    private static void WaitUntilStarved(Func<int> holding, string what)
    {
        int minimum = MinimumThreads();
        ScenarioContext.WaitUntil(() => holding() >= minimum + 2 && ThreadPool.PendingWorkItemCount > 0, $"{minimum + 2} {what} and work is queued");
    }

    private static int MinimumThreads()
    {
        ThreadPool.GetMinThreads(out int workers, out _);
        return workers;
    }
}
