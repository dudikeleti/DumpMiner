// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Settlement;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Trap for deadlock rules, and for a rule that rules a deadlock out: a thread waits for a task while it holds a lock that
/// others wait for. The locks alone do not show whether the task needs the lock.
/// </summary>
internal sealed class LockHeldOverTaskScenario : Scenario
{
    private const int Bookings = 4;

    public override string Name => "lock-held-over-task";

    public override string Title => "Lock held while its owner waits for a slow task (trap)";

    public override string Description =>
        "Thread DayClose locks the day's book and waits in Task.WaitAll for an export that takes ten minutes and does not " +
        "touch the book. Four Booking threads wait for the lock until then. If the task needed the lock, this would be a " +
        "deadlock; the export needs none, so the threads go on once it is done, and a deadlock finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["deadlock"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("lock-contention", [Subject.Type(facts["lockType"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var book = new DayBook(new DateOnly(2026, 3, 31));
        using var locked = new ManualResetEventSlim();
        int ownerId = 0;
        var owner = ScenarioContext.StartThread("DayClose", () =>
        {
            ownerId = Environment.CurrentManagedThreadId;
            DayClose.Close(book, Task.Delay(TimeSpan.FromMinutes(10)), locked);
        });
        locked.Wait();

        var waiterIds = new int[Bookings];
        var waiters = Enumerable.Range(0, Bookings)
            .Select(i => ScenarioContext.StartThread($"Booking-{i + 1}", () =>
            {
                waiterIds[i] = Environment.CurrentManagedThreadId;
                DayClose.Book(book, 100m + i);
            }))
            .ToArray();

        ScenarioContext.WaitUntil(
            () => waiters.Append(owner).All(static t => (t.ThreadState & ThreadState.WaitSleepJoin) != 0),
            "DayClose and every Booking thread are blocked");

        // Let the waiters go from spinning to blocking on the contended lock.
        Thread.Sleep(500);

        return new JsonObject
        {
            ["lockType"] = typeof(DayBook).FullName,
            ["owner"] = new JsonObject
            {
                ["name"] = owner.Name,
                ["managedThreadId"] = ownerId,
                ["method"] = "DumpMiner.Corpus.Scenarios.Settlement.DayClose.Close",
            },
            ["waitingMethod"] = "DumpMiner.Corpus.Scenarios.Settlement.DayClose.Book",
            ["waiters"] = new JsonArray([.. waiterIds.Select(static id => (JsonNode)new JsonObject { ["managedThreadId"] = id })]),
        };
    }
}
