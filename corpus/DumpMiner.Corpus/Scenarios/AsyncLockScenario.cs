// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Backoffice;
using DumpMiner.Corpus.Scenarios.Storefront;
using DumpMiner.UnoptimizedCorpus;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Async calls that wait for a <c>SemaphoreSlim</c> of a live service that no call or thread that can still run holds,
/// and a trap of calls that wait for gates that something holds or that are not locks.
/// </summary>
internal sealed class AsyncLockScenario : Scenario
{
    private const int Quotes = 25;
    private const int Refreshes = 15;
    private const int Conversions = 12;
    private const int Loads = 10;
    private const int CachedQuotes = 60;
    private const int Exports = 20;
    private const int Appends = 15;
    private const int Consumers = 12;
    private const int Reads = 10;
    private const int Postings = 10;
    private const int Entries = 10;

    private readonly bool _leaked;

    private AsyncLockScenario(string name, string title, string description, bool leaked)
    {
        Name = name;
        Title = title;
        Description = description;
        _leaked = leaked;
    }

    public static AsyncLockScenario Leaked { get; } = new(
        "async-lock-leak",
        "Async calls wait for the gate of a live service that nothing holds",
        "PriceBook.Instance lets one call at a time through a SemaphoreSlim(1, 1); a refresh of a product the price feed " +
        "does not list returns without releasing it, so 25 calls of PriceBook.QuoteAsync and 15 of PriceBook.RefreshAsync " +
        "wait for it forever, and two threads wait for it in PriceBook.Quote: one in SemaphoreSlim.Wait on the gate's own " +
        "lock, from before any call waited, and one on a wait in the gate's list, from after; the store's host keeps the " +
        "price book on its stack while it sleeps in Thread.Sleep(Timeout.Infinite). RateTable.RefreshAsync holds " +
        "the gate of RateTable.Instance while it awaits a reply that the rates service forgot, so it waits forever, and so " +
        "do the 12 calls of RateTable.ConvertAsync that wait for the gate. CatalogSync.SyncAllAsync, in an assembly " +
        "compiled without optimizations, holds the gate of CatalogSync.Instance while it awaits CatalogSync.LoadPageAsync, " +
        "which waits for the same gate, as do 10 more page loads. Every call is still referenced, as a server keeps the " +
        "requests it serves.",
        leaked: true);

    public static AsyncLockScenario Busy { get; } = new(
        "async-busy-locks",
        "Trap: async calls wait for gates that something holds, or that are not locks",
        "60 calls wait for the gate of QuoteCache.Instance, which a refresh holds while it waits an hour; 20 exports wait " +
        "for a SemaphoreSlim(4) whose 4 slots exports hold for an hour; 15 appends wait for the gate of " +
        "JournalWriter.Instance, which a thread holds while it flushes for an hour; 12 consumers wait for the signal of an " +
        "empty WorkQueue, which only a new item releases; one round of the Replicator waits while an operator's pause holds " +
        "its gate; 10 reads wait for the gate of InvoiceArchive.Instance, in an assembly compiled without optimizations, " +
        "which a compaction holds while it waits an hour; the gate of SearchIndex.Instance was kept by a failed rebuild, but " +
        "nothing waits for it; and 10 postings wait for the gate of Till.Instance, which a thread holds in a local of " +
        "its own while it waits in SemaphoreSlim.Wait for the gate of the vault, which a cash count holds for an hour; " +
        "and 10 entries wait for the gate of GeneralLedger.Instance, which a recalculation on a pooled ValueTask builder " +
        "holds while it waits an hour, referenced only by its delay. No call waits forever, so an async-hang finding is a " +
        "false positive.",
        leaked: false);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override bool HasAsyncMethods => true;

    public override string Problem => _leaked ? "async-hang" : "none";

    public override IReadOnlyList<string> TrapFor => _leaked ? [] : ["async-hang"];

    // One finding per method that waits, naming the field that holds its gate when it waits for one.
    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. facts.Select(static fact => fact.Key)
            .Where(static key => key.EndsWith("Method", StringComparison.Ordinal))
            .Select(key => key[..^"Method".Length])
            .Select(group => new ExpectedFinding(
                Problem,
                [
                    Subject.Method(facts[$"{group}Method"]!.GetValue<string>()),
                    .. facts[$"{group}Field"] is { } field ? [Subject.Field(field.GetValue<string>())] : (Subject[])[],
                ])),
    ];

    public override JsonObject Arrange(ScenarioContext context) => _leaked ? ArrangeLeaked() : ArrangeBusy();

    private static JsonObject ArrangeLeaked()
    {
        // Each step on a thread that ends, so no stack in the dump keeps the address of a call, a gate or a service.
        ScenarioContext.StartThread("Price refresh", () => PriceBook.Instance.RefreshAsync("sku-retired").GetAwaiter().GetResult()).Join();
        Thread early = WaitInQuote("Price printer");
        ScenarioContext.StartThread("Requests", () =>
        {
            PriceBook prices = PriceBook.Instance;
            for (int i = 0; i < Quotes; i++)
            {
                StoreCalls.InFlight.Add(prices.QuoteAsync(Sku(i)));
            }

            for (int i = 0; i < Refreshes; i++)
            {
                StoreCalls.InFlight.Add(prices.RefreshAsync(Sku(i)));
            }

            RateTable rates = RateTable.Instance;
            StoreCalls.InFlight.Add(rates.RefreshAsync("GBP"));
            for (int i = 0; i < Conversions; i++)
            {
                StoreCalls.InFlight.Add(rates.ConvertAsync(i, "EUR"));
            }

            CatalogSync catalog = CatalogSync.Instance;
            CatalogSync.InFlight.Add(catalog.SyncAllAsync(3));
            for (int page = 0; page < Loads; page++)
            {
                CatalogSync.InFlight.Add(catalog.LoadPageAsync(page));
            }
        }).Join();
        Thread late = WaitInQuote("Price board");
        Thread host = ScenarioContext.StartThread("Store host", StoreHost.Run);
        WaitUntilBlocked(host, "the store host sleeps");
        GC.Collect();

        return new JsonObject
        {
            ["quoteMethod"] = "DumpMiner.Corpus.Scenarios.Storefront.PriceBook.QuoteAsync",
            ["quoteCalls"] = Quotes,
            ["quoteWaits"] = "unheld-lock",
            ["quoteField"] = "DumpMiner.Corpus.Scenarios.Storefront.PriceBook._gate",
            ["refreshMethod"] = "DumpMiner.Corpus.Scenarios.Storefront.PriceBook.RefreshAsync",
            ["refreshCalls"] = Refreshes,
            ["refreshWaits"] = "unheld-lock",
            ["refreshField"] = "DumpMiner.Corpus.Scenarios.Storefront.PriceBook._gate",

            // The store's host keeps the price book on its stack, but sleeps for good, so it cannot release the gate.
            ["quoteSleepingThread"] = host.ManagedThreadId,
            ["refreshSleepingThread"] = host.ManagedThreadId,
            ["convertMethod"] = "DumpMiner.Corpus.Scenarios.Storefront.RateTable.ConvertAsync",
            ["convertCalls"] = Conversions,
            ["convertWaits"] = "unheld-lock",
            ["convertField"] = "DumpMiner.Corpus.Scenarios.Storefront.RateTable._gate",

            // The refresh that holds the rate table's gate waits forever for its reply, so it cannot release the gate.
            ["rateRefreshMethod"] = "DumpMiner.Corpus.Scenarios.Storefront.RateTable.RefreshAsync",
            ["rateRefreshCalls"] = 1,
            ["rateRefreshWaits"] = "completion-source",

            // The sync that holds the catalog's gate waits through its first page load, which is a call of the load
            // method like the other 10.
            ["loadMethod"] = "DumpMiner.UnoptimizedCorpus.CatalogSync.LoadPageAsync",
            ["loadCalls"] = Loads + 1,
            ["loadWaits"] = "unheld-lock",
            ["loadField"] = "DumpMiner.UnoptimizedCorpus.CatalogSync._gate",
            ["loadStateMachines"] = "class",

            // The threads that wait for each gate in SemaphoreSlim.Wait, and the one that waits on the gate's own lock,
            // from before any call waited; the other waits on a wait in the gate's list, from after.
            ["waitingThreads"] = new JsonObject
            {
                ["DumpMiner.Corpus.Scenarios.Storefront.PriceBook._gate"] = new JsonArray(early.ManagedThreadId, late.ManagedThreadId),
            },
            ["threadOnItsLock"] = early.ManagedThreadId,
        };
    }

    private static JsonObject ArrangeBusy()
    {
        ScenarioContext.StartThread("Requests", () =>
        {
            QuoteCache quotes = QuoteCache.Instance;
            BackofficeCalls.InFlight.Add(quotes.RefreshAsync());
            for (int i = 0; i < CachedQuotes; i++)
            {
                BackofficeCalls.InFlight.Add(quotes.GetAsync(Sku(i)));
            }

            for (int i = 0; i < ExportThrottle.Slots + Exports; i++)
            {
                BackofficeCalls.InFlight.Add(ExportThrottle.Instance.ExportAsync(i));
            }

            WorkQueue work = WorkQueue.Instance;
            for (int i = 0; i < Consumers; i++)
            {
                BackofficeCalls.InFlight.Add(work.ConsumeAsync());
            }

            Replicator replicator = Replicator.Instance;
            replicator.PauseAsync().GetAwaiter().GetResult();
            BackofficeCalls.InFlight.Add(replicator.ReplicateAsync());

            InvoiceArchive archive = InvoiceArchive.Instance;
            InvoiceArchive.InFlight.Add(archive.CompactAsync());
            for (int i = 0; i < Reads; i++)
            {
                InvoiceArchive.InFlight.Add(archive.ReadAsync(i));
            }

            SearchIndex.Instance.RebuildAsync([]).GetAwaiter().GetResult();
            BackofficeCalls.InFlight.Add(Vault.Instance.CountAsync());

            // Only the delay that the recalculation awaits references its call.
            Forget(GeneralLedger.Instance.RecalculateAsync());
            for (int i = 0; i < Entries; i++)
            {
                BackofficeCalls.InFlight.Add(GeneralLedger.Instance.PostAsync(i));
            }
        }).Join();

        Thread flusher = ScenarioContext.StartThread("Journal flusher", JournalWriter.Instance.Flush);
        WaitUntilBlocked(flusher, "the journal flusher holds the gate");
        Thread closer = ScenarioContext.StartThread("Till closer", Till.Instance.Close);
        WaitUntilBlocked(closer, "the till closer waits for the vault");
        ScenarioContext.StartThread("Requests", () =>
        {
            for (int i = 0; i < Appends; i++)
            {
                BackofficeCalls.InFlight.Add(JournalWriter.Instance.AppendAsync(Sku(i)));
            }

            for (int i = 0; i < Postings; i++)
            {
                BackofficeCalls.InFlight.Add(Till.Instance.PostAsync(i));
            }
        }).Join();
        GC.Collect();

        return new JsonObject
        {
            ["waitsIn"] = new JsonArray(
                $"{typeof(BackofficeCalls).FullName}.{nameof(BackofficeCalls.InFlight)}",
                $"{typeof(InvoiceArchive).FullName}.{nameof(InvoiceArchive.InFlight)}"),

            // Each gate that calls wait for, with how many wait and the calls or threads inside it.
            ["quoteCacheWaits"] = CachedQuotes,
            ["exportWaits"] = Exports,
            ["exportSlots"] = ExportThrottle.Slots,
            ["journalWaits"] = Appends,
            ["journalFlusher"] = flusher.ManagedThreadId,
            ["workQueueWaits"] = Consumers,
            ["replicatorWaits"] = 1,
            ["archiveWaits"] = Reads,
            ["tillWaits"] = Postings,
            ["tillCloser"] = closer.ManagedThreadId,
            ["ledgerWaits"] = Entries,

            // The calls that the verdict tells of, since nothing is found: those of the three methods with the most, and how
            // many other methods have some.
            ["waitingCalls"] = new JsonArray(
                WaitingCalls($"{typeof(QuoteCache).FullName}.{nameof(QuoteCache.GetAsync)}", CachedQuotes, "a SemaphoreSlim"),
                WaitingCalls($"{typeof(ExportThrottle).FullName}.{nameof(ExportThrottle.ExportAsync)}", Exports, "a SemaphoreSlim"),
                WaitingCalls($"{typeof(JournalWriter).FullName}.{nameof(JournalWriter.AppendAsync)}", Appends, "a SemaphoreSlim")),
            ["otherWaitingMethods"] = 5,

            // The tasks the rule checks: the wait of each call for its gate.
            ["checkedTasks"] = CachedQuotes + Exports + Appends + Consumers + 1 + Reads + Postings + Entries,
        };
    }

    /// <summary>The calls of a method that wait, and what each waits for, as the verdict names it.</summary>
    internal static JsonObject WaitingCalls(string method, int calls, string awaited) => new() { ["method"] = method, ["calls"] = calls, ["for"] = awaited };

    /// <summary>Lets a call run on without keeping its <c>ValueTask</c>.</summary>
    private static void Forget(ValueTask call) => _ = call;

    /// <summary>Starts a thread that waits for the price book's gate in <c>PriceBook.Quote</c>, and returns once it waits.</summary>
    private static Thread WaitInQuote(string name)
    {
        Thread thread = ScenarioContext.StartThread(name, () => PriceBook.Instance.Quote("sku-0"));
        WaitUntilBlocked(thread, $"the {name.ToLowerInvariant()} waits for the price book");
        return thread;
    }

    /// <summary>Waits until <paramref name="thread"/> has been blocked for a while, past any spinning before its wait.</summary>
    private static void WaitUntilBlocked(Thread thread, string what)
    {
        for (int settled = 0; settled < 5; settled++)
        {
            ScenarioContext.WaitUntil(() => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0, what);
            Thread.Sleep(50);
        }
    }

    private static string Sku(int i) => string.Create(CultureInfo.InvariantCulture, $"sku-{i}");
}
