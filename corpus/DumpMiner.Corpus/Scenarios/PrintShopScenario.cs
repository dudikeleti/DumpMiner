// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.PrintShop;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Pairs and trios of threads where one waits for another through something other than a <c>lock</c>: a reader-writer
/// lock, a cancellation callback, a thread, a task, a writer in the queue. In one case the other thread waits for the first
/// one, a deadlock; in the trap it works, and the same waits end when it is done.
/// </summary>
internal sealed class PrintShopScenario : Scenario
{
    private static readonly TimeSpan Work = TimeSpan.FromMinutes(30);

    private readonly bool _deadlocked;
    private readonly Dictionary<string, int> _threads = [];

    private PrintShopScenario(string name, string title, string description, bool deadlocked)
    {
        Name = name;
        Title = title;
        Description = description;
        _deadlocked = deadlocked;
    }

    public static PrintShopScenario Deadlocked { get; } = new(
        "deadlock-mixed-waits",
        "Six deadlocks that pass through something other than a lock statement",
        "A print shop's threads block each other in six separate circles. PriceChange holds a ReaderWriterLockSlim as its writer " +
        "and waits for the audit log's lock, whose owner AuditClose waits to read the prices. PressFinish holds a press's lock and disposes a " +
        "cancellation registration, whose callback on PressCancel waits for that lock. CourierStop holds the parcels' lock and joins " +
        "CourierWorker, which waits for it. LedgerClose holds the sales' lock and blocks on an async method, whose Task.Run waits for that " +
        "lock on a pool thread. ListPrint reads the prices and waits for a task that wants to read them too, on a thread that waits behind " +
        "ListChange, which waits to write until ListPrint is done. StockCount holds the stock's lock and waits up to 30 minutes for a task that needs it.",
        deadlocked: true);

    public static PrintShopScenario InProgress { get; } = new(
        "mixed-waits-in-progress",
        "The waits of deadlock-mixed-waits, for work that needs none of the locks (trap)",
        "The same threads hold the same locks and wait in the same calls as in deadlock-mixed-waits, but what each circle's last thread does " +
        "needs no lock: it works for half an hour. Every wait ends when the work does, so a deadlock finding is a false positive.",
        deadlocked: false);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _deadlocked ? "deadlock" : "none";

    public override IReadOnlyList<string> TrapFor => _deadlocked ? [] : ["deadlock"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        _deadlocked
            ? [.. facts["circles"]!.AsArray().Select(c => new ExpectedFinding(Problem, [.. c!["threads"]!.AsArray().Select(t => Subject.Thread(t!["managedThreadId"]!.GetValue<int>()))]))]
            : [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        ChangePriceWhileTheLogCloses();
        FinishJobThatIsCanceled();
        StopCourier();
        CloseLedger();
        PrintListWhileItChanges();
        CountStock();

        // Let the threads go from spinning to blocking.
        Thread.Sleep(500);
        return new JsonObject
        {
            ["circles"] = new JsonArray(
                Circle("PriceChange", "AuditClose"),
                Circle("PressFinish", "PressCancel"),
                Circle("CourierStop", "CourierWorker"),
                Circle("LedgerClose", "LedgerWrite"),
                Circle("ListPrint", "ListCover", "ListChange"),
                Circle("StockCount", "StockCounter")),
        };
    }

    private JsonObject Circle(params string[] threads) => new JsonObject
    {
        ["threads"] = new JsonArray([.. threads.Select(t => (JsonNode)new JsonObject { ["name"] = t, ["managedThreadId"] = _threads[t] })]),
    };

    private void ChangePriceWhileTheLogCloses()
    {
        var log = new AuditLog();
        var prices = new PriceList();
        using var closing = new ManualResetEventSlim();
        using var changing = new ManualResetEventSlim();
        Thread close = Run("AuditClose", () => log.Close(closing.Set, () =>
        {
            changing.Wait();
            return _deadlocked ? $"a poster costs {prices.Of("poster")}" : DoWork("closed");
        }));
        closing.Wait();
        Thread change = Run("PriceChange", () => prices.Change("poster", 13.25m, entry =>
        {
            changing.Set();
            log.Record(entry);
        }));
        changing.Wait();
        WaitUntilBlocked(close, change);
    }

    private void FinishJobThatIsCanceled()
    {
        using var finishing = new ManualResetEventSlim();
        using var aborting = new ManualResetEventSlim();
        var job = new CancellationTokenSource();
        Press? press = null;
        press = new Press(() =>
        {
            aborting.Set();
            if (_deadlocked)
            {
                press!.Stop();
            }
            else
            {
                DoWork("plates cooled");
            }
        });
        press.Start(job.Token);
        Thread finish = Run("PressFinish", () => press.Finish(() =>
        {
            finishing.Set();
            aborting.Wait();
        }));
        finishing.Wait();
        Thread cancel = Run("PressCancel", job.Cancel);
        aborting.Wait();
        WaitUntilBlocked(cancel);
        Thread.Sleep(100);
        _ = finish;
    }

    private void StopCourier()
    {
        var courier = new Courier();
        using var stopping = new ManualResetEventSlim();
        Thread worker = Run("CourierWorker", () =>
        {
            stopping.Wait();
            if (_deadlocked)
            {
                courier.Next();
            }
            else
            {
                DoWork("delivered");
            }
        });
        courier.Worker = worker;
        Thread stop = Run("CourierStop", () => courier.Stop(stopping.Set));
        stopping.Wait();
        WaitUntilBlocked(worker, stop);
    }

    private void CloseLedger()
    {
        using var writing = new ManualResetEventSlim();
        var ledger = new SalesLedger(l =>
        {
            Note("LedgerWrite");
            writing.Set();
            if (_deadlocked)
            {
                l.Sum();
            }
            else
            {
                DoWork("written");
            }
        });
        Thread close = Run("LedgerClose", ledger.CloseDay);
        writing.Wait();
        WaitUntilBlocked(close);
    }

    private void PrintListWhileItChanges()
    {
        var prices = new PriceList();
        using var reading = new ManualResetEventSlim();
        using var queued = new ManualResetEventSlim();
        using var covering = new ManualResetEventSlim();
        Thread print = Run("ListPrint", () => prices.Print(() =>
        {
            reading.Set();
            queued.Wait();
            return LongRunning("ListCover", () =>
            {
                covering.Set();
                if (_deadlocked)
                {
                    prices.Of("flyer");
                }
                else
                {
                    DoWork("cover");
                }
            });
        }));
        reading.Wait();
        Thread change = Run("ListChange", () => prices.Change("flyer", 0.21m, static _ => { }));
        ScenarioContext.WaitUntil(() => prices.WaitingToWrite == 1, "ListChange waits to write");
        queued.Set();
        covering.Wait();
        WaitUntilBlocked(print, change);
    }

    private void CountStock()
    {
        var stock = new PaperStock();
        using var counting = new ManualResetEventSlim();
        Thread count = Run("StockCount", () => stock.Count(() => LongRunning("StockCounter", () =>
        {
            counting.Set();
            if (_deadlocked)
            {
                stock.Sheets("A4");
            }
            else
            {
                DoWork("counted");
            }
        })));
        counting.Wait();
        WaitUntilBlocked(count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T DoWork<T>(T result)
    {
        Thread.Sleep(Work);
        return result;
    }

    // A long-running task has a thread of its own.
    private Task LongRunning(string name, Action body) => Task.Factory.StartNew(
        () =>
        {
            Note(name);
            body();
        },
        CancellationToken.None,
        TaskCreationOptions.LongRunning,
        TaskScheduler.Default);

    private Thread Run(string name, Action body) => ScenarioContext.StartThread(name, () =>
    {
        Note(name);
        body();
    });

    private void Note(string thread)
    {
        lock (_threads)
        {
            _threads[thread] = Environment.CurrentManagedThreadId;
        }
    }

    private static void WaitUntilBlocked(params Thread[] threads) =>
        ScenarioContext.WaitUntil(() => threads.All(static t => (t.ThreadState & ThreadState.WaitSleepJoin) != 0), "the threads are blocked");
}
