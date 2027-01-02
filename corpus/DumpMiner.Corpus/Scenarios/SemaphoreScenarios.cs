// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Threads that wait for a <see cref="SemaphoreSlim"/> that lets one of them in at a time.</summary>
internal sealed class SemaphoreLockScenario : Scenario
{
    private const int Desks = 5;
    private const int Counters = 4;

    public override string Name => "semaphore-lock-contention";

    public override string Title => "Desks that wait for the SemaphoreSlim of one franking machine";

    public override string Description =>
        "Six desks frank letters on one FrankingMachine, whose Frank method takes a SemaphoreSlim(1, 1) and gives it back. One desk franks for ten " +
        "minutes, and the threads of the other five wait in the same method. Five counters do the same with the PostalScale, whose SemaphoreSlim(1) " +
        "has no highest count: one weighs for ten minutes, and four wait.";

    public override string Problem => "lock-contention";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [Expected(facts["machine"]!), Expected(facts["scale"]!)];

    private ExpectedFinding Expected(JsonNode queue) => new(Problem,
    [
        Subject.Type(typeof(SemaphoreSlim).FullName!),
        Subject.Thread(queue["inside"]!.GetValue<int>()),
        Subject.Method(queue["waitingMethod"]!.GetValue<string>()),
    ]);

    public override JsonObject Arrange(ScenarioContext context) => new()
    {
        ["machine"] = Queue("Desk", Desks, new FrankingMachine().Frank, "DumpMiner.Corpus.Scenarios.FrankingMachine.Frank"),
        ["scale"] = Queue("Counter", Counters, new PostalScale().Weigh, "DumpMiner.Corpus.Scenarios.PostalScale.Weigh"),
    };

    private static JsonObject Queue(string name, int waiting, Action<TimeSpan, ManualResetEventSlim> work, string method)
    {
        using var started = new ManualResetEventSlim();
        Thread first = ScenarioContext.StartThread($"{name}-0", () => work(TimeSpan.FromMinutes(10), started));
        started.Wait();

        Thread[] others = [.. Enumerable.Range(1, waiting).Select(i => ScenarioContext.StartThread($"{name}-{i}", () => work(TimeSpan.Zero, started)))];
        ScenarioContext.WaitUntil(() => others.All(static t => (t.ThreadState & ThreadState.WaitSleepJoin) != 0), "every other thread waits for its turn");
        return new JsonObject
        {
            ["waitingMethod"] = method,
            ["inside"] = first.ManagedThreadId,
            ["waiters"] = new JsonArray([.. others.Select(static t => (JsonNode)t.ManagedThreadId)]),
        };
    }
}

/// <summary>The one franking machine of a post office.</summary>
internal sealed class FrankingMachine
{
    private readonly SemaphoreSlim _turn = new(1, 1);

    public int Franked { get; private set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Frank(TimeSpan duration, ManualResetEventSlim started)
    {
        _turn.Wait();
        try
        {
            started.Set();
            PostOffice.Work(duration);
            Franked++;
        }
        finally
        {
            _turn.Release();
        }
    }
}

/// <summary>The one scale of a post office. Its semaphore starts at one, and nothing says that it can never let more in.</summary>
internal sealed class PostalScale
{
    private readonly SemaphoreSlim _free = new(1);

    public int Weighed { get; private set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Weigh(TimeSpan duration, ManualResetEventSlim started)
    {
        _free.Wait();
        started.Set();
        PostOffice.Work(duration);
        Weighed++;
        _free.Release();
    }
}

/// <summary>What the machines of a post office have in common.</summary>
internal static class PostOffice
{
    public static void Work(TimeSpan duration)
    {
        DateTime until = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < until)
        {
            Thread.Sleep(50);
        }
    }
}

/// <summary>Threads that wait for semaphores that are no locks: for work, for one of several places, and for a place that another thread clears.</summary>
internal sealed class SemaphoreWorkersScenario : Scenario
{
    private const int Sorters = 5;
    private const int Places = 3;
    private const int Vans = 8;
    private const int Loaders = 7;

    public override string Name => "semaphore-workers";

    public override string Title => "Sorters that wait for parcels, vans for a place at the ramp, and loaders for an empty chute (trap)";

    public override string Description =>
        "Five Sorter threads take parcels from one SortingBelt, whose SemaphoreSlim(0, 1) says that one has come: one of them sorts a parcel, and four wait for " +
        "the next. Eight vans unload at a LoadingRamp whose SemaphoreSlim(3, 3) has three places: three unload, and five wait. Seven " +
        "loaders put a crate each on a ParcelChute that has place for one, which a SemaphoreSlim(1, 1) counts: a porter has taken the first crate and carries it, the " +
        "second one is on the chute, and five loaders wait. The sorters wait for work, the ramp lets in as many as it was made for, and the loaders wait for " +
        "the porter, so a lock-contention finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["lock-contention"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var belt = new SortingBelt();
        Thread[] sorters = [.. Enumerable.Range(1, Sorters).Select(i => ScenarioContext.StartThread($"Sorter-{i}", belt.Sort))];
        belt.Put(TimeSpan.FromMinutes(10));
        ScenarioContext.WaitUntil(() => belt.Sorting == 1, "one sorter has the parcel");

        var ramp = new LoadingRamp(Places);
        Thread[] vans = [.. Enumerable.Range(1, Vans).Select(i => ScenarioContext.StartThread($"Van-{i}", () => ramp.Unload(TimeSpan.FromMinutes(10))))];
        ScenarioContext.WaitUntil(() => ramp.Unloading == Places && ramp.Arrived == Vans, "the ramp is full");

        var chute = new ParcelChute();
        Thread porter = ScenarioContext.StartThread("Porter", chute.Carry);
        Thread[] loaders = [.. Enumerable.Range(1, Loaders).Select(i => ScenarioContext.StartThread($"Loader-{i}", () => chute.Put(TimeSpan.FromMinutes(10))))];
        ScenarioContext.WaitUntil(() => loaders.Count(static t => t.IsAlive) == Loaders - 2, "one crate is carried and one is on the chute");
        Thread[] waiting = [.. loaders.Where(static t => t.IsAlive)];
        ScenarioContext.WaitUntil(() => sorters.Concat(vans).Concat(waiting).Append(porter).All(static t => (t.ThreadState & ThreadState.WaitSleepJoin) != 0), "every thread waits or sleeps");

        return new JsonObject
        {
            ["sortingMethod"] = "DumpMiner.Corpus.Scenarios.SortingBelt.Sort",
            ["sorters"] = new JsonArray([.. sorters.Select(static t => (JsonNode)t.ManagedThreadId)]),
            ["unloadingMethod"] = "DumpMiner.Corpus.Scenarios.LoadingRamp.Unload",
            ["vans"] = new JsonArray([.. vans.Select(static t => (JsonNode)t.ManagedThreadId)]),
            ["places"] = Places,
            ["loadingMethod"] = "DumpMiner.Corpus.Scenarios.ParcelChute.Put",
            ["loaders"] = new JsonArray([.. waiting.Select(static t => (JsonNode)t.ManagedThreadId)]),
        };
    }
}

/// <summary>Parcels to sort, one at a time, each announced by a semaphore.</summary>
internal sealed class SortingBelt
{
    private readonly SemaphoreSlim _arrived = new(0, 1);
    private TimeSpan _parcel;
    private int _sorting;

    public int Sorting => Volatile.Read(ref _sorting);

    public void Put(TimeSpan duration)
    {
        _parcel = duration;
        _arrived.Release();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Sort()
    {
        while (true)
        {
            _arrived.Wait();
            Interlocked.Increment(ref _sorting);
            PostOffice.Work(_parcel);
            Interlocked.Decrement(ref _sorting);
        }
    }
}

/// <summary>A ramp at which a few vans can unload at the same time.</summary>
internal sealed class LoadingRamp(int places)
{
    private readonly SemaphoreSlim _places = new(places, places);
    private int _arrived;
    private int _unloading;

    public int Arrived => Volatile.Read(ref _arrived);

    public int Unloading => Volatile.Read(ref _unloading);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Unload(TimeSpan duration)
    {
        Interlocked.Increment(ref _arrived);
        _places.Wait();
        try
        {
            Interlocked.Increment(ref _unloading);
            PostOffice.Work(duration);
            Interlocked.Decrement(ref _unloading);
        }
        finally
        {
            _places.Release();
        }
    }
}

/// <summary>A chute with place for one crate, which the porter clears.</summary>
internal sealed class ParcelChute
{
    private readonly SemaphoreSlim _free = new(1, 1);
    private readonly SemaphoreSlim _filled = new(0, 1);
    private TimeSpan _crate;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Put(TimeSpan crate)
    {
        _free.Wait();
        bool put = false;
        try
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(crate, TimeSpan.Zero);
            _crate = crate;
            put = true;
        }
        finally
        {
            if (put)
            {
                _filled.Release();
            }
            else
            {
                _free.Release();
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Carry()
    {
        while (true)
        {
            _filled.Wait();
            TimeSpan crate = _crate;
            _free.Release();
            PostOffice.Work(crate);
        }
    }
}
