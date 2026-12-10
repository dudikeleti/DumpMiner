// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for deadlock rules: many threads wait for a lock whose owner is busy, but no thread waits in a cycle.</summary>
internal sealed class BusyLockScenario : Scenario
{
    private const int Waiters = 6;

    public override string Name => "busy-lock";

    public override string Title => "Contended lock without a deadlock (trap)";

    public override string Description =>
        "Thread StockRebuild holds the warehouse lock while it rebuilds stock for minutes, sleeping between steps. " +
        "Six Reserve threads wait for that lock. The owner waits for no other lock, so there is no cycle: " +
        "the lock is contended, not deadlocked, and a deadlock finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["deadlock"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("lock-contention", [Subject.Type(facts["lockType"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var warehouse = new Inventory.Warehouse("central");
        using var locked = new ManualResetEventSlim();
        int ownerId = 0;
        var owner = ScenarioContext.StartThread("StockRebuild", () =>
        {
            ownerId = Environment.CurrentManagedThreadId;
            Inventory.StockService.Rebuild(warehouse, locked);
        });
        locked.Wait();

        var waiterIds = new int[Waiters];
        var waiters = Enumerable.Range(0, Waiters)
            .Select(i => ScenarioContext.StartThread($"Reserve-{i + 1}", () =>
            {
                waiterIds[i] = Environment.CurrentManagedThreadId;
                Inventory.StockService.Reserve(warehouse);
            }))
            .ToArray();

        ScenarioContext.WaitUntil(
            () => waiters.All(t => (t.ThreadState & ThreadState.WaitSleepJoin) != 0),
            "every Reserve thread is blocked");

        // Let the waiters go from spinning to blocking on the contended lock.
        Thread.Sleep(500);

        return new JsonObject
        {
            ["lockType"] = typeof(Inventory.Warehouse).FullName,
            ["owner"] = new JsonObject
            {
                ["name"] = owner.Name,
                ["managedThreadId"] = ownerId,
                ["method"] = "DumpMiner.Corpus.Scenarios.Inventory.StockService.Rebuild",
            },
            ["waitingMethod"] = "DumpMiner.Corpus.Scenarios.Inventory.StockService.Reserve",
            ["waiters"] = new JsonArray(
                [.. waiters.Select((t, i) => (JsonNode)new JsonObject { ["name"] = t.Name, ["managedThreadId"] = waiterIds[i] })]),
        };
    }
}
