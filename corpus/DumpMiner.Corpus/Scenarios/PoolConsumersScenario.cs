// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Dispatch;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for DM0007: pool threads held by socket reads and a sleeping poller, but idle threads to spare and nothing queued.</summary>
internal sealed class PoolConsumersScenario : Scenario
{
    private const int Consumers = 6;

    // Short work items that run after the consumers and leave their threads idle.
    private const int Errands = 4;

    private static int s_errandsDone;

    public override string Name => "pool-consumers";

    public override string Title => "Pool threads held by socket consumers and a sleeping poller, with idle threads and nothing queued (trap)";

    public override string Description =>
        "6 consumers of the warehouse's event stream run StockEventConsumers.Consume on thread-pool threads and wait in " +
        "NetworkStream.Read for events that do not come, and LinkHealth.Poll sleeps on another pool thread between " +
        "checks. The server raised the pool's minimum above what they hold, as servers that keep such work on the pool " +
        "do, and short errands that ran afterwards left threads idle. No work waits in the pool's queue and idle threads " +
        "are ready for it, so a thread-pool starvation finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["thread-pool-starvation"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        ThreadPool.GetMinThreads(out int workers, out int completionPorts);
        int minimum = Math.Max(workers, Consumers + 1 + Errands + Environment.ProcessorCount);
        ThreadPool.SetMinThreads(minimum, completionPorts);
        var warehouse = new MuteWarehouse();
        for (int i = 0; i < Consumers; i++)
        {
            ThreadPool.QueueUserWorkItem(StockEventConsumers.Consume, warehouse.EndPoint);
        }

        ThreadPool.QueueUserWorkItem(LinkHealth.Poll, null);
        ScenarioContext.WaitUntil(() => StockEventConsumers.Reading == Consumers && LinkHealth.Polling == 1, "the consumers read and the poller sleeps");
        for (int i = 0; i < Errands; i++)
        {
            ThreadPool.QueueUserWorkItem(static _ => Interlocked.Increment(ref s_errandsDone), null);
        }

        ScenarioContext.WaitUntil(
            () => Volatile.Read(ref s_errandsDone) == Errands && ThreadPool.PendingWorkItemCount == 0 && ThreadPool.ThreadCount > Consumers + 1,
            "the errands ran, nothing is queued, and a pool thread is idle");
        return new JsonObject
        {
            ["consumers"] = Consumers,
            ["consumerMethod"] = "DumpMiner.Corpus.Scenarios.Dispatch.StockEventConsumers.Consume",
            ["pollerMethod"] = "DumpMiner.Corpus.Scenarios.Dispatch.LinkHealth.Poll",
            ["minimumIdleThreads"] = ThreadPool.ThreadCount - Consumers - 1,
            ["minimumThreads"] = minimum,
        };
    }
}
