// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Many threads wait to read under a <see cref="ReaderWriterLockSlim"/> whose writer does slow work.</summary>
internal sealed class WriterLockScenario : Scenario
{
    private const int Readers = 8;

    public override string Name => "writer-lock-contention";

    public override string Title => "Readers that wait for a slow writer of a reader-writer lock";

    public override string Description =>
        "Thread TimetableImport enters a departure board's ReaderWriterLockSlim as its writer and then imports the new timetable, line by line, " +
        "for ten minutes. Eight Passenger threads call DepartureBoard.NextFrom, which reads under the same lock, so all of " +
        "them wait until the import is done.";

    public override string Problem => "lock-contention";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Type(typeof(ReaderWriterLockSlim).FullName!), Subject.Thread(facts["owner"]!["managedThreadId"]!.GetValue<int>()), Subject.Method(facts["waitingMethod"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var board = new DepartureBoard();
        using var importing = new ManualResetEventSlim();
        int writerId = 0;
        Thread writer = ScenarioContext.StartThread("TimetableImport", () =>
        {
            writerId = Environment.CurrentManagedThreadId;
            board.Import(importing);
        });
        importing.Wait();

        var readerIds = new int[Readers];
        Thread[] readers =
        [
            .. Enumerable.Range(0, Readers).Select(i => ScenarioContext.StartThread($"Passenger-{i + 1}", () =>
            {
                Volatile.Write(ref readerIds[i], Environment.CurrentManagedThreadId);
                board.NextFrom("Harbour");
            })),
        ];
        ScenarioContext.WaitUntil(() => board.Waiting == Readers, "every Passenger thread waits to read");

        return new JsonObject
        {
            ["owner"] = new JsonObject
            {
                ["name"] = writer.Name,
                ["managedThreadId"] = writerId,
                ["method"] = "DumpMiner.Corpus.Scenarios.DepartureBoard.Import",
            },
            ["waitingMethod"] = "DumpMiner.Corpus.Scenarios.DepartureBoard.NextFrom",
            ["waiters"] = new JsonArray([.. readers.Select((t, i) => (JsonNode)new JsonObject { ["name"] = t.Name, ["managedThreadId"] = readerIds[i] })]),
        };
    }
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
