// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Threads that wait for a <see cref="Mutex"/> with a name, which a thread in another method holds.</summary>
internal sealed class NamedMutexScenario : Scenario
{
    private const int Lanes = 6;

    public override string Name => "named-mutex-contention";

    public override string Title => "Lanes of a weighbridge that wait for the Mutex of a shared file";

    public override string Description =>
        "Several programs write to one file of weighings, so each takes a Mutex with a name, which SharedFiles keeps in a static field. " +
        "Thread Archiver holds it in WeighingArchive.Compress for ten minutes, and the threads of six lanes wait for it in " +
        "Weighbridge.Record. A Mutex records its owner only in some runtimes, so the threads that wait are what a dump always shows.";

    public override string Problem => "lock-contention";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Type(typeof(Mutex).FullName!), Subject.Method(facts["waitingMethod"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var held = new ManualResetEventSlim();
        int archiverId = 0;
        Thread archiver = ScenarioContext.StartThread("Archiver", () =>
        {
            archiverId = Environment.CurrentManagedThreadId;
            WeighingArchive.Compress(held);
        });
        held.Wait();

        Thread[] lanes = [.. Enumerable.Range(1, Lanes).Select(lane => ScenarioContext.StartThread($"Lane-{lane}", () => Weighbridge.Record(lane, 1000 * lane)))];
        ScenarioContext.WaitUntil(() => Weighbridge.Waiting == Lanes, "every lane is about to wait for the Mutex");

        // .NET 11 does not mark a thread as waiting while it waits for a Mutex with a name outside Windows, so give the lanes time.
        Thread.Sleep(500);

        return new JsonObject
        {
            ["owner"] = new JsonObject { ["name"] = archiver.Name, ["managedThreadId"] = archiverId, ["method"] = "DumpMiner.Corpus.Scenarios.WeighingArchive.Compress" },
            ["waitingMethod"] = "DumpMiner.Corpus.Scenarios.Weighbridge.Record",
            ["waiters"] = new JsonArray([.. lanes.Select(static t => (JsonNode)t.ManagedThreadId)]),
        };
    }
}

/// <summary>What the programs of the weighbridge share.</summary>
internal static class SharedFiles
{
    public static readonly Mutex Weighings = new(initiallyOwned: false, string.Create(CultureInfo.InvariantCulture, $"DumpMiner.Corpus.Weighings-{Environment.ProcessId}"));
}

/// <summary>The weighbridge, which writes each weighing to the shared file.</summary>
internal static class Weighbridge
{
    private static readonly List<string> Written = [];
    private static int s_waiting;

    public static int Waiting => Volatile.Read(ref s_waiting);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Record(int lane, int kilograms)
    {
        Interlocked.Increment(ref s_waiting);
        SharedFiles.Weighings.WaitOne();
        try
        {
            Written.Add(string.Create(CultureInfo.InvariantCulture, $"{lane};{kilograms}"));
        }
        finally
        {
            SharedFiles.Weighings.ReleaseMutex();
        }
    }
}

/// <summary>Compresses the shared file while it holds the file's Mutex.</summary>
internal static class WeighingArchive
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Compress(ManualResetEventSlim held)
    {
        SharedFiles.Weighings.WaitOne();
        try
        {
            held.Set();
            DateTime until = DateTime.UtcNow.AddMinutes(10);
            while (DateTime.UtcNow < until)
            {
                Thread.Sleep(50);
            }
        }
        finally
        {
            SharedFiles.Weighings.ReleaseMutex();
        }
    }
}

/// <summary>Threads that wait for a <see cref="Mutex"/> in the method in which another thread holds it.</summary>
internal sealed class MutexScenario : Scenario
{
    private const int Tills = 5;

    public override string Name => "mutex-contention";

    public override string Title => "Tills that wait for the Mutex of one receipt printer";

    public override string Description =>
        "Six tills print on one ReceiptPrinter, whose Print method takes a Mutex. One till prints a receipt that takes ten minutes, " +
        "and the threads of the other five wait for the Mutex in the same method.";

    public override string Problem => "lock-contention";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Type(typeof(Mutex).FullName!), Subject.Thread(facts["owner"]!["managedThreadId"]!.GetValue<int>()), Subject.Method(facts["waitingMethod"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var printer = new ReceiptPrinter();
        using var printing = new ManualResetEventSlim();
        Thread first = ScenarioContext.StartThread("Till-0", () => printer.Print(TimeSpan.FromMinutes(10), printing));
        printing.Wait();

        Thread[] tills = [.. Enumerable.Range(1, Tills).Select(till => ScenarioContext.StartThread($"Till-{till}", () => printer.Print(TimeSpan.Zero, printing)))];
        ScenarioContext.WaitUntil(
            () => printer.Waiting == Tills && tills.All(static t => (t.ThreadState & ThreadState.WaitSleepJoin) != 0),
            "every other till waits for the Mutex");

        return new JsonObject
        {
            ["owner"] = new JsonObject { ["name"] = first.Name, ["managedThreadId"] = first.ManagedThreadId },
            ["waitingMethod"] = "DumpMiner.Corpus.Scenarios.ReceiptPrinter.Print",
            ["waiters"] = new JsonArray([.. tills.Select(static t => (JsonNode)t.ManagedThreadId)]),
        };
    }
}

/// <summary>The one receipt printer of a shop.</summary>
internal sealed class ReceiptPrinter
{
    private readonly Mutex _access = new();
    private int _waiting;

    public int Waiting => Volatile.Read(ref _waiting);

    public int Printed { get; private set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Print(TimeSpan duration, ManualResetEventSlim printing)
    {
        Interlocked.Increment(ref _waiting);
        _access.WaitOne();
        Interlocked.Decrement(ref _waiting);
        try
        {
            printing.Set();
            DateTime until = DateTime.UtcNow + duration;
            while (DateTime.UtcNow < until)
            {
                Thread.Sleep(50);
            }

            Printed++;
        }
        finally
        {
            _access.ReleaseMutex();
        }
    }
}

/// <summary>Threads that wait for work on one <see cref="AutoResetEvent"/>, in a program that also holds a <see cref="Mutex"/>.</summary>
internal sealed class EventWorkersScenario : Scenario
{
    private const int Couriers = 6;

    // Keeps a second copy of the program from starting, as many programs do: held from the start and never waited for.
    private static readonly Mutex SingleInstance = new(initiallyOwned: true, string.Create(CultureInfo.InvariantCulture, $"DumpMiner.Corpus.Dispatch-{Environment.ProcessId}"));

    public override string Name => "event-workers";

    public override string Title => "Six couriers that wait for work on one event (trap)";

    public override string Description =>
        "Six Courier threads wait in ParcelQueue.Take for the AutoResetEvent that each new parcel sets, and there is no parcel. " +
        "The program also holds a Mutex with a name from its start, so that no second copy of it runs, and no thread waits for that one. " +
        "The threads wait for work, not for a lock, so a lock-contention finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["lock-contention"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        GC.KeepAlive(SingleInstance);
        var parcels = new ParcelQueue();
        Thread[] couriers = [.. Enumerable.Range(1, Couriers).Select(i => ScenarioContext.StartThread($"Courier-{i}", () => parcels.Take()))];
        ScenarioContext.WaitUntil(
            () => parcels.Waiting == Couriers && couriers.All(static t => (t.ThreadState & ThreadState.WaitSleepJoin) != 0),
            "every courier waits for a parcel");

        return new JsonObject
        {
            ["waitingMethod"] = "DumpMiner.Corpus.Scenarios.ParcelQueue.Take",
            ["waiters"] = new JsonArray([.. couriers.Select(static t => (JsonNode)t.ManagedThreadId)]),
        };
    }
}

/// <summary>Parcels to deliver, each announced by an event.</summary>
internal sealed class ParcelQueue
{
    private readonly AutoResetEvent _arrived = new(false);
    private readonly Queue<string> _parcels = [];
    private int _waiting;

    public int Waiting => Volatile.Read(ref _waiting);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Take()
    {
        Interlocked.Increment(ref _waiting);
        while (true)
        {
            _arrived.WaitOne();
            lock (_parcels)
            {
                if (_parcels.TryDequeue(out string? parcel))
                {
                    return parcel;
                }
            }
        }
    }
}
