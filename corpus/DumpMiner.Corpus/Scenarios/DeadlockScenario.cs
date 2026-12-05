// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Two threads take the same two locks in opposite order.</summary>
internal sealed class DeadlockScenario : Scenario
{
    public override string Name => "deadlock";

    public override string Title => "Lock-order deadlock between two threads";

    public override string Description =>
        "Thread Transfer-1 locks the checking account and then waits for the savings account. " +
        "Thread Transfer-2 locks the savings account and then waits for the checking account. " +
        "Each holds the lock the other needs, so both wait forever.";

    public override string Problem => "deadlock";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        new(Problem, [
            .. facts["threads"]!.AsArray().Select(t => Subject.Thread(t!["managedThreadId"]!.GetValue<int>())),
            Subject.Type(facts["lockType"]!.GetValue<string>())]),
    ];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("lock-contention", [Subject.Type(facts["lockType"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var checking = new Banking.Account("checking");
        var savings = new Banking.Account("savings");

        var bothHoldFirstLock = new Barrier(2);
        int id1 = 0, id2 = 0;
        var t1 = ScenarioContext.StartThread("Transfer-1", () =>
        {
            id1 = Environment.CurrentManagedThreadId;
            Banking.Ledger.Transfer(checking, savings, bothHoldFirstLock);
        });
        var t2 = ScenarioContext.StartThread("Transfer-2", () =>
        {
            id2 = Environment.CurrentManagedThreadId;
            Banking.Ledger.Transfer(savings, checking, bothHoldFirstLock);
        });

        ScenarioContext.WaitUntil(
            () => bothHoldFirstLock.CurrentPhaseNumber == 1 &&
                  (t1.ThreadState & ThreadState.WaitSleepJoin) != 0 &&
                  (t2.ThreadState & ThreadState.WaitSleepJoin) != 0,
            "both transfer threads are blocked");

        // Let both threads go from spinning to blocking on the contended locks.
        Thread.Sleep(500);

        return new JsonObject
        {
            ["lockType"] = typeof(Banking.Account).FullName,
            ["blockingMethod"] = "DumpMiner.Corpus.Scenarios.Banking.Ledger.Transfer",
            ["threads"] = new JsonArray(
                new JsonObject { ["name"] = "Transfer-1", ["managedThreadId"] = id1, ["holds"] = "checking", ["waitsFor"] = "savings" },
                new JsonObject { ["name"] = "Transfer-2", ["managedThreadId"] = id2, ["holds"] = "savings", ["waitsFor"] = "checking" }),
        };
    }
}
