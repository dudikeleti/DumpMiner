// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.PrintShop;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Pairs and trios of threads where one waits for another through something other than a <c>lock</c>: a reader-writer
/// lock, a cancellation callback, a thread, a task, a writer in the queue, a static constructor, an event. In one case the
/// other thread waits for the first one, a deadlock; in the trap it works, or another one can end the same wait.
/// </summary>
internal sealed class PrintShopScenario : Scenario
{
    private static readonly TimeSpan Work = TimeSpan.FromMinutes(30);

    private static System.Threading.Timer? s_switch;
    private static System.Threading.Timer? s_mail;

    private readonly bool _deadlocked;
    private readonly bool _bindery;
    private readonly Dictionary<string, int> _threads = [];

    private PrintShopScenario(string name, string title, string description, bool deadlocked, bool bindery = false)
    {
        Name = name;
        Title = title;
        Description = description;
        _deadlocked = deadlocked;
        _bindery = bindery;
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

    public static PrintShopScenario DeadlockedInBindery { get; } = new(
        "deadlock-through-signals",
        "Deadlocks through a static constructor, an event and a child task",
        "Five circles in the print shop's bindery. FontUse runs the static constructor of Fonts, which joins FontReader, which calls " +
        "a method of Fonts and so waits for the static constructor to end. PaperUse gives a static field of Papers its value, for which it " +
        "joins PaperReader, which reads that field. FoldClear holds the lock of a FoldingMachine's sheets and waits " +
        "for the event _stopped, which only Stop sets, and FoldStop waits in Stop for that lock. BookClose holds the jobs' lock " +
        "and waits for a task that has ended but for its child, which waits for the lock on the thread BookIndex. DeskClose joins DeskPack, " +
        "which waits for a book on a PackingDesk, and puts the last one there only after that.",
        deadlocked: true,
        bindery: true);

    public static PrintShopScenario SignalsInProgress { get; } = new(
        "signals-in-progress",
        "The waits of deadlock-through-signals, which something else ends (trap)",
        "The threads of deadlock-through-signals wait in the same calls, but FontReader, PaperReader and BookIndex work for half an hour and need " +
        "nothing that is held, a timer stops the machine, a StitchingMachine, with SwitchOff, which sets the event without the lock, and " +
        "another timer puts a letter on the desk, a MailDesk. " +
        "A deadlock finding is a false positive.",
        deadlocked: false,
        bindery: true);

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
        string[][] circles = _bindery ? ArrangeBindery() : ArrangeShop();

        // Let the threads go from spinning to blocking.
        Thread.Sleep(500);
        return new JsonObject { ["circles"] = new JsonArray([.. circles.Select(Circle)]) };
    }

    private string[][] ArrangeShop()
    {
        ChangePriceWhileTheLogCloses();
        FinishJobThatIsCanceled();
        StopCourier();
        CloseLedger();
        PrintListWhileItChanges();
        CountStock();
        return
        [
            ["PriceChange", "AuditClose"],
            ["PressFinish", "PressCancel"],
            ["CourierStop", "CourierWorker"],
            ["LedgerClose", "LedgerWrite"],
            ["ListPrint", "ListCover", "ListChange"],
            ["StockCount", "StockCounter"],
        ];
    }

    private string[][] ArrangeBindery()
    {
        ReadFonts();
        ReadPapers();
        ClearMachine();
        CloseBook();
        CloseDesk();
        return [["FontUse", "FontReader"], ["PaperUse", "PaperReader"], ["FoldClear", "FoldStop"], ["BookClose", "BookIndex"], ["DeskClose", "DeskPack"]];
    }

    private JsonNode Circle(string[] threads) => new JsonObject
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

    private void ReadFonts()
    {
        using var reading = new ManualResetEventSlim();
        FontFolder.Read = found =>
        {
            Note("FontReader");
            reading.Set();
            found(_deadlocked ? "Garamond" : DoWork("Garamond"));
        };
        Thread use = Run("FontUse", static () => _ = Fonts.Count);
        reading.Wait();
        WaitUntilBlocked(use);
    }

    private void ReadPapers()
    {
        using var reading = new ManualResetEventSlim();
        PaperFolder.Read = () =>
        {
            int largest = 0;
            Thread reader = Run("PaperReader", () =>
            {
                reading.Set();
                largest = _deadlocked ? PaperShelf.Largest() : DoWork(841);
            });
            reader.Join();
            return [420, largest];
        };
        Thread use = Run("PaperUse", static () => _ = PaperShelf.Largest());
        reading.Wait();
        WaitUntilBlocked(use);
    }

    private void ClearMachine()
    {
        using var clearing = new ManualResetEventSlim();
        var folding = new FoldingMachine();
        var stitching = new StitchingMachine();
        Thread clear = Run("FoldClear", () =>
        {
            if (_deadlocked)
            {
                folding.Clear(clearing.Set);
            }
            else
            {
                stitching.Clear(clearing.Set);
            }
        });
        clearing.Wait();
        Thread stop = Run("FoldStop", _deadlocked ? folding.Stop : stitching.Stop);
        if (!_deadlocked)
        {
            s_switch = new System.Threading.Timer(static machine => ((StitchingMachine)machine!).SwitchOff(), stitching, Work, Timeout.InfiniteTimeSpan);
        }

        WaitUntilBlocked(clear, stop);
    }

    private void CloseBook()
    {
        using var indexing = new ManualResetEventSlim();
        var book = new JobBook();
        Thread close = Run("BookClose", () => book.Close(() => Task.Factory.StartNew(
            () =>
            {
                _ = Task.Factory.StartNew(
                    () =>
                    {
                        Note("BookIndex");
                        indexing.Set();
                        if (_deadlocked)
                        {
                            book.Copies();
                        }
                        else
                        {
                            DoWork("indexed");
                        }
                    },
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning | TaskCreationOptions.AttachedToParent,
                    TaskScheduler.Default);
            },
            CancellationToken.None,
            TaskCreationOptions.None,
            TaskScheduler.Default)));
        indexing.Wait();
        WaitUntilBlocked(close);
    }

    private void CloseDesk()
    {
        var packing = new PackingDesk();
        var mail = new MailDesk();
        Thread pack = Run("DeskPack", () => _ = _deadlocked ? packing.Take() : mail.Take());
        Thread close = Run("DeskClose", () =>
        {
            if (_deadlocked)
            {
                packing.Close(pack);
            }
            else
            {
                mail.Close(pack);
            }
        });
        if (!_deadlocked)
        {
            s_mail = new System.Threading.Timer(static desk => ((MailDesk)desk!).Put("the evening mail"), mail, Work, Timeout.InfiniteTimeSpan);
        }

        WaitUntilBlocked(pack, close);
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
