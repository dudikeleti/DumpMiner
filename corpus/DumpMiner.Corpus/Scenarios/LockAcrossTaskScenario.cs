// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Settlement;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// A thread that waits for tasks while it holds a lock that others wait for. No circle of locks shows whether that is a
/// deadlock: it is one when the tasks need the lock, and only a slow lock when they do not.
/// </summary>
internal sealed class LockAcrossTaskScenario : Scenario
{
    private const int Bookings = 4;

    private readonly bool _tasksNeedTheLock;

    private LockAcrossTaskScenario(string name, string title, string description, bool tasksNeedTheLock)
    {
        Name = name;
        Title = title;
        Description = description;
        _tasksNeedTheLock = tasksNeedTheLock;
    }

    public static LockAcrossTaskScenario Deadlocked { get; } = new(
        "deadlock-lock-and-tasks",
        "Deadlock between a lock and the tasks that need it",
        "Thread DayClose locks the day's book, starts the last four bookings as tasks and waits for them in Task.WaitAll " +
        "before it releases the lock. Each booking locks the same book, so the tasks wait for DayClose and DayClose waits " +
        "for the tasks: a deadlock with one lock, which no circle of locks shows.",
        tasksNeedTheLock: true);

    public static LockAcrossTaskScenario Slow { get; } = new(
        "lock-held-over-task",
        "Lock held while its owner waits for a slow task (trap)",
        "Thread DayClose locks the day's book and waits in Task.WaitAll for an export that takes ten minutes and does not " +
        "touch the book. Four Booking threads wait for the lock until then. The stacks look as in deadlock-lock-and-tasks, " +
        "but the export needs no lock, so the threads go on once it is done: a deadlock finding is a false positive.",
        tasksNeedTheLock: false);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _tasksNeedTheLock ? "deadlock" : "none";

    public override IReadOnlyList<string> TrapFor => _tasksNeedTheLock ? [] : ["deadlock"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        _tasksNeedTheLock ? [new(Problem, [Subject.Thread(facts["owner"]!["managedThreadId"]!.GetValue<int>()), Subject.Type(facts["lockType"]!.GetValue<string>())])] : [];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("lock-contention", [Subject.Type(facts["lockType"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var book = new DayBook(new DateOnly(2026, 3, 31));
        using var locked = new ManualResetEventSlim();
        var waiterIds = new int[Bookings];
        Action Booking(int number) => () =>
        {
            Volatile.Write(ref waiterIds[number], Environment.CurrentManagedThreadId);
            DayClose.Book(book, 100m + number);
        };

        int ownerId = 0;
        var owner = ScenarioContext.StartThread("DayClose", () =>
        {
            ownerId = Environment.CurrentManagedThreadId;

            // Long-running tasks, so that each has a thread of its own however few the pool has.
            Func<Task[]> work = _tasksNeedTheLock
                ? () => [.. Enumerable.Range(0, Bookings).Select(i => Task.Factory.StartNew(Booking(i), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default))]
                : static () => [Task.Delay(TimeSpan.FromMinutes(10))];
            DayClose.Close(book, work, locked);
        });
        locked.Wait();
        if (!_tasksNeedTheLock)
        {
            for (int i = 0; i < Bookings; i++)
            {
                ScenarioContext.StartThread($"Booking-{i + 1}", Booking(i));
            }
        }

        ScenarioContext.WaitUntil(
            () => waiterIds.All(static id => id != 0) && (owner.ThreadState & ThreadState.WaitSleepJoin) != 0,
            "every booking runs and DayClose waits");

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
