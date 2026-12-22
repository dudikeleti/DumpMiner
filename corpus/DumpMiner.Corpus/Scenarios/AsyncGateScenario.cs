// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Gateways;
using DumpMiner.UnoptimizedCorpus;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Async calls that wait for a completion source that only a static field holds and that nothing completes, in an
/// optimized build and in one compiled as a debug build compiles it, and with threads that hold a source but sleep for
/// good.
/// </summary>
internal sealed class AsyncGateScenario : Scenario
{
    private const int Requests = 100;

    public override string Name => "async-static-gate";

    public override string Title => "Async calls wait for a completion source that only a static field holds";

    public override string Description =>
        "100 requests run OrderGateway.HandleRequestAsync, which awaits LoadOrderAsync, which awaits QueryDatabaseAsync, " +
        "which awaits the TaskCompletionSource in the static field OrderGateway.Opened; nothing completes it, and " +
        "Task.WhenAll of the requests is kept too. A thread blocks on the same task, started on Task.Wait itself, so its " +
        "stack references the task but has no frame of the program. ArchiveGateway does the same for 100 more requests, with a completion " +
        "source of its own, in an assembly compiled without optimizations, as a debug build is, so its state machines " +
        "are classes. A thread that holds OrderGateway's source sleeps in Thread.Sleep(Timeout.InfiniteTimeSpan). " +
        "ReplicaGateway, in the same assembly, creates its source in a method that starts 100 more requests and then sleeps " +
        "in Thread.Sleep(-1), as a program's main thread does to keep running, so that frame keeps the new source in a " +
        "slot of its own. Code could still complete each source through its field, so the rule can only suspect that " +
        "the calls wait forever.";

    public override bool HasAsyncMethods => true;

    public override string Problem => "async-hang";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        new(Problem, [Subject.Method(facts["gateMethod"]!.GetValue<string>()), Subject.Field(facts["gateField"]!.GetValue<string>())]),
        new(Problem, [Subject.Method(facts["archiveMethod"]!.GetValue<string>()), Subject.Field(facts["archiveField"]!.GetValue<string>())]),
        new(Problem, [Subject.Method(facts["replicaMethod"]!.GetValue<string>()), Subject.Field(facts["replicaField"]!.GetValue<string>())]),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On a thread that ends, so no stack in the dump keeps the address of a waiting call or of what it waits for.
        ScenarioContext.StartThread("Requests", () =>
        {
            OrderGateway.Serve(Requests);
            ArchiveGateway.Serve(Requests);
        }).Join();
        Thread waiter = OrderGateway.BlockUntilOpen();
        Thread host = OrderGateway.HoldWhileAsleep();
        using var replicaStarted = new ManualResetEventSlim();
        Thread replica = ScenarioContext.StartThread("Replica server", () => ReplicaGateway.ServeAndSleep(Requests, replicaStarted.Set));
        replicaStarted.Wait();
        ScenarioContext.WaitUntil(() => (waiter.ThreadState & ThreadState.WaitSleepJoin) != 0, "the waiter blocks on the order database");
        ScenarioContext.WaitUntil(() => (host.ThreadState & ThreadState.WaitSleepJoin) != 0, "the database host sleeps");
        ScenarioContext.WaitUntil(() => (replica.ThreadState & ThreadState.WaitSleepJoin) != 0, "the replica server sleeps");
        GC.Collect();

        return new JsonObject
        {
            ["gateMethod"] = "DumpMiner.Corpus.Scenarios.Gateways.OrderGateway.QueryDatabaseAsync",
            ["gateCalls"] = Requests,
            ["gateCallsPerHolder"] = Requests,
            ["gateWaits"] = "static-completion-source",
            ["gateField"] = $"{typeof(OrderGateway).FullName}.{nameof(OrderGateway.Opened)}",
            ["gateStateMachines"] = "struct",

            // A thread whose stack references the task, but which runs no code of the program, only waits.
            ["gateBlockedThread"] = waiter.ManagedThreadId,
            ["archiveMethod"] = "DumpMiner.UnoptimizedCorpus.ArchiveGateway.QueryDatabaseAsync",
            ["archiveCalls"] = Requests,
            ["archiveCallsPerHolder"] = Requests,
            ["archiveWaits"] = "static-completion-source",
            ["archiveField"] = $"{typeof(ArchiveGateway).FullName}.{nameof(ArchiveGateway.Opened)}",
            ["archiveStateMachines"] = "class",

            // Threads that run code of the program and reference a source, but sleep for good.
            ["gateSleepingThread"] = host.ManagedThreadId,
            ["replicaMethod"] = "DumpMiner.UnoptimizedCorpus.ReplicaGateway.QueryDatabaseAsync",
            ["replicaCalls"] = Requests,
            ["replicaCallsPerHolder"] = Requests,
            ["replicaWaits"] = "static-completion-source",
            ["replicaField"] = $"{typeof(ReplicaGateway).FullName}.s_opened",
            ["replicaStateMachines"] = "class",
            ["replicaSleepingThread"] = replica.ManagedThreadId,
        };
    }
}
