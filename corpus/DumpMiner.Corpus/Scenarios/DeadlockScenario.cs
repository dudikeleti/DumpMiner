// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Threads take the same locks in different orders, so each holds the lock the next one needs.</summary>
internal sealed class DeadlockScenario(
    string name,
    string title,
    string description,
    int threads,
    Type lockType,
    Action<Banking.Account, Banking.Account, Barrier> transfer) : Scenario
{
    private static readonly string[] AccountNames = ["checking", "savings", "brokerage"];

    private readonly int _threads = threads;
    private readonly Type _lockType = lockType;
    private readonly Action<Banking.Account, Banking.Account, Barrier> _transfer = transfer;

    public static DeadlockScenario TwoThreads { get; } = new(
        "deadlock",
        "Lock-order deadlock between two threads",
        "Thread Transfer-1 locks the checking account and then waits for the savings account. " +
        "Thread Transfer-2 locks the savings account and then waits for the checking account. " +
        "Each holds the lock the other needs, so both wait forever.",
        threads: 2,
        typeof(Banking.Account),
        Banking.Ledger.Transfer);

    public static DeadlockScenario ThreeThreads { get; } = new(
        "deadlock-three-way",
        "Lock-order deadlock in a cycle of three threads",
        "Transfer-1 holds checking and waits for savings, Transfer-2 holds savings and waits for brokerage, and " +
        "Transfer-3 holds brokerage and waits for checking. No two threads wait for each other; the cycle only " +
        "closes through all three.",
        threads: 3,
        typeof(Banking.Account),
        Banking.Ledger.Transfer);

#if NET9_0_OR_GREATER
    public static DeadlockScenario ThreadingLock { get; } = new(
        "threading-lock-deadlock",
        "Lock-order deadlock on System.Threading.Lock",
        "The two transfers of the deadlock case, but each account is guarded by its own System.Threading.Lock " +
        "instead of lock (account). Such a lock records its owner in the Lock object rather than in a sync block, " +
        "on every runtime.",
        threads: 2,
        typeof(Lock),
        Banking.Ledger.TransferGuarded);
#endif

    public override string Name { get; } = name;

    public override string Title { get; } = title;

    public override string Description { get; } = description;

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
        var accounts = AccountNames.Take(_threads).Select(name => new Banking.Account(name)).ToArray();
        var allHoldFirstLock = new Barrier(_threads);
        var ids = new int[_threads];
        var threads = new Thread[_threads];
        for (int i = 0; i < _threads; i++)
        {
            int self = i;
            var (from, to) = (accounts[i], accounts[(i + 1) % _threads]);
            threads[i] = ScenarioContext.StartThread($"Transfer-{i + 1}", () =>
            {
                ids[self] = Environment.CurrentManagedThreadId;
                _transfer(from, to, allHoldFirstLock);
            });
        }

        ScenarioContext.WaitUntil(
            () => allHoldFirstLock.CurrentPhaseNumber == 1 && threads.All(t => (t.ThreadState & ThreadState.WaitSleepJoin) != 0),
            "every transfer thread is blocked");

        // Let the threads go from spinning to blocking on the contended locks.
        Thread.Sleep(500);

        return new JsonObject
        {
            ["lockType"] = _lockType.FullName,
            ["blockingMethod"] = $"{_transfer.Method.DeclaringType!.FullName}.{_transfer.Method.Name}",
            ["threads"] = new JsonArray(
            [
                .. threads.Select((t, i) => (JsonNode)new JsonObject
                {
                    ["name"] = t.Name,
                    ["managedThreadId"] = ids[i],
                    ["holds"] = accounts[i].Name,
                    ["waitsFor"] = accounts[(i + 1) % _threads].Name,
                }),
            ]),
        };
    }
}
