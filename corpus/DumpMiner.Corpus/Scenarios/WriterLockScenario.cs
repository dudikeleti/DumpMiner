// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Many threads wait to read under a <see cref="ReaderWriterLockSlim"/> whose writer does slow work.</summary>
internal sealed class WriterLockScenario : Scenario
{
    private const int Readers = 8;
    private const int Buyers = 5;

    public override string Name => "writer-lock-contention";

    public override string Title => "Readers that wait for a slow writer of a reader-writer lock, and for one that only may write";

    public override string Description =>
        "Thread TimetableImport enters a departure board's ReaderWriterLockSlim as its writer and then imports the new timetable, line by line, " +
        "for ten minutes. Eight Passenger threads call DepartureBoard.NextFrom, which reads under the same lock, so all of " +
        "them wait until the import is done. A fare table has such a lock too, which FareTable.PriceOf enters in upgradeable mode, " +
        "because it adds a price now and then: thread FareAudit works out a price in there for ten minutes, and as only one " +
        "thread at a time can be in that mode, five Buyer threads that only want to read wait for it.";

    public override string Problem => "lock-contention";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [.. new[] { facts, facts["upgradeable"]! }.Select(l =>
            new ExpectedFinding(Problem, [Subject.Type(typeof(ReaderWriterLockSlim).FullName!), Subject.Thread(l["owner"]!["managedThreadId"]!.GetValue<int>()), Subject.Method(l["waitingMethod"]!.GetValue<string>())]))];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var board = new DepartureBoard();
        using var importing = new ManualResetEventSlim();
        Thread writer = ScenarioContext.StartThread("TimetableImport", () => board.Import(importing));
        importing.Wait();
        Thread[] readers = Start("Passenger", Readers, () => board.NextFrom("Harbour"));

        var fares = new FareTable();
        Thread audit = ScenarioContext.StartThread("FareAudit", () => fares.PriceOf("Island"));
        ScenarioContext.WaitUntil(() => fares.IsWorking, "the audit works out a price");
        Thread[] buyers = Start("Buyer", Buyers, () => fares.PriceOf("Harbour"));
        ScenarioContext.WaitUntil(() => board.Waiting == Readers && fares.Waiting == Buyers, "every Passenger and every Buyer thread waits to read");

        JsonObject facts = Lock("DepartureBoard.Import", writer, "DepartureBoard.NextFrom", readers);
        facts["upgradeable"] = Lock("FareTable.WorkOut", audit, "FareTable.PriceOf", buyers);
        return facts;
    }

    private static Thread[] Start(string name, int count, Action run) => [.. Enumerable.Range(1, count).Select(i => ScenarioContext.StartThread($"{name}-{i}", run))];

    private static JsonObject Lock(string ownerMethod, Thread owner, string waitingMethod, Thread[] waiters) => new()
    {
        ["owner"] = new JsonObject
        {
            ["name"] = owner.Name,
            ["managedThreadId"] = owner.ManagedThreadId,
            ["method"] = $"DumpMiner.Corpus.Scenarios.{ownerMethod}",
        },
        ["waitingMethod"] = $"DumpMiner.Corpus.Scenarios.{waitingMethod}",
        ["waiters"] = new JsonArray([.. waiters.Select(static t => (JsonNode)new JsonObject { ["name"] = t.Name, ["managedThreadId"] = t.ManagedThreadId })]),
    };
}

/// <summary>The next departure from each stop, which passengers read and the nightly import replaces.</summary>
internal sealed class DepartureBoard
{
    private readonly ReaderWriterLockSlim _gate = new();
    private readonly Dictionary<string, TimeOnly> _next = new() { ["Harbour"] = new(7, 42), ["Market"] = new(7, 55) };

    public int Waiting => _gate.WaitingReadCount;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public TimeOnly NextFrom(string stop)
    {
        _gate.EnterReadLock();
        try
        {
            return _next[stop];
        }
        finally
        {
            _gate.ExitReadLock();
        }
    }

    /// <summary>Imports a whole timetable under the lock, although only the last step needs it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Import(ManualResetEventSlim entered)
    {
        _gate.EnterWriteLock();
        try
        {
            entered.Set();
            DateTime until = DateTime.UtcNow.AddMinutes(10);
            while (DateTime.UtcNow < until)
            {
                Thread.Sleep(50);
                _next["Market"] = _next["Market"].AddMinutes(1);
            }
        }
        finally
        {
            _gate.ExitWriteLock();
        }
    }
}

/// <summary>What a ticket to each stop costs, worked out when somebody first asks.</summary>
internal sealed class FareTable
{
    private readonly ReaderWriterLockSlim _access = new();
    private readonly Dictionary<string, decimal> _prices = new() { ["Harbour"] = 2.40m };
    private volatile bool _working;

    public bool IsWorking => _working;

    public int Waiting => _access.WaitingUpgradeCount;

    // The defect: everybody reads in the mode that only one thread at a time can have.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public decimal PriceOf(string stop)
    {
        _access.EnterUpgradeableReadLock();
        try
        {
            if (!_prices.TryGetValue(stop, out decimal price))
            {
                price = WorkOut(stop);
                _access.EnterWriteLock();
                _prices[stop] = price;
                _access.ExitWriteLock();
            }

            return price;
        }
        finally
        {
            _access.ExitUpgradeableReadLock();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private decimal WorkOut(string stop)
    {
        _working = true;
        DateTime until = DateTime.UtcNow.AddMinutes(10);
        decimal price = stop.Length;
        while (DateTime.UtcNow < until)
        {
            Thread.Sleep(50);
            price += 0.01m;
        }

        return price;
    }
}
