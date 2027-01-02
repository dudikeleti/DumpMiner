// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Fulfillment;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Async calls that wait for a task nothing can complete, and a trap of async calls that wait for a reason.</summary>
internal sealed class AsyncHangScenario : Scenario
{
    private const int Reservations = 40;

    // The trap's reservations that still wait for their replies.
    private const int PendingReservations = 30;
    private const int Batches = 5;
    private const int LinesPerBatch = 3;

    // One sheet for a whole batch of shipments: thousands of calls await its one render task.
    private const int Shipments = 4_100;
    private const int Pickups = 20;
    private const int Exports = 10;
    private const int PartsPerExport = 4;
    private const int Waits = 20;
    private const int Heartbeats = 5;
    private const int Forgotten = 30;
    private const int ManifestExports = 10;
    private const int LedgerClaims = 5_000;

    // Room for the dropped waits without a garbage collection.
    private const long NoGcBytes = 16 * 1024 * 1024;

    private readonly bool _hung;

    private AsyncHangScenario(string name, string title, string description, bool hung)
    {
        Name = name;
        Title = title;
        Description = description;
        _hung = hung;
    }

    public static AsyncHangScenario Hung { get; } = new(
        "async-hang",
        "Async calls wait forever for tasks nothing can complete",
        "OrderDesk.ReserveAsync and ReserveLinesAsync call InventoryRpc.CallAsync, which registers a " +
        "TaskCompletionSource for the reply and awaits it; InventoryRpc.ExpireStale then disposes and forgets all 55 " +
        "calls without completing them, so only their records, whose finalizers Dispose suppressed and which no " +
        "collection has removed yet, reference their completion sources. LabelPrinter.PrintAsync awaits the task that " +
        "renders the label sheet, which the sheet creates and nothing starts, for 4,100 shipments on one sheet. " +
        "CarrierDesk.WaitForPickupAsync subscribes a lambda that completes its wait to a new PickupWatcher that it never " +
        "starts, for 20 parcels: only the waiting call references the watcher. PickupNotice.FollowAsync, an async " +
        "iterator, awaits Task.WhenAll of the first parcel's pickup, the same task as its call, and of its delivery, " +
        "which the same watcher would report. Reports.ExportAsync writes the 4 parts of each of 10 reports through " +
        "ReportExport.WritePartAsync, which takes the export's SemaphoreSlim; the first part fails to render and returns " +
        "without releasing it, so the 30 other parts wait for it forever. Every one of these calls is still referenced, " +
        "as a server keeps the requests it serves, and waits forever.",
        hung: true);

    public static AsyncHangScenario Waiting { get; } = new(
        "async-waits",
        "Trap: async calls that wait for something that can still complete them",
        "30 reservations wait for replies that InventoryRpc still expects; 20 reminders for timers; 20 approvals for a " +
        "timeout through a CancellationTokenSource; 5 heartbeats for Task.Delay(Timeout.Infinite), which waits until the " +
        "process exits by design; 20 restock waits for StockAlerts, which holds their alerts weakly; 20 quotes for " +
        "Task.WhenAny of two completion sources nothing references and an hour's delay, and 20 more for such a source " +
        "through WaitAsync with an hour's timeout; 20 nightly jobs for tasks that NightlyBatch has queued but not " +
        "started; 20 handoffs for a completion source that another async call completes after an hour; 20 loads for a " +
        "SemaphoreSlim that is held; 20 scan waits for scanners that a native driver holds through GC handles; 20 claims " +
        "for completion sources that a static ConditionalWeakTable holds, keyed by tickets only the calls hold; 20 waits " +
        "for a cancellation token linked to a static one; 20 receivers of completion sources that only a relay holds, " +
        "whose call a static field holds and which waits for a completion source that only a thread waiting for the next " +
        "message holds; 20 waits for packing slots that the packing station's thread keeps in a thread-static list; 20 " +
        "bookings of couriers whose calls were abandoned and will fail when the garbage collector finalizes them; 20 " +
        "dock bookings for completion sources at the end of a static array of 5,000 slots, and 20 claims for completion " +
        "sources at the end of a static dictionary of 5,000 claims; and the 3 later parts of each of 10 manifests, which " +
        "wait for a gate that the first part holds while it waits an hour. 20 orders wait for the opening of the " +
        "warehouse, 20 picks for a stock release and 20 flushes for the process to exit, each through a completion " +
        "source of a static field that a thread waiting for the first delivery, a timer due in an hour or a handler of " +
        "AppDomain.ProcessExit also holds. Two quotes that lost the races Task.WhenAny " +
        "ran for them still pend, and nothing waits for them. 30 more pickup waits that nothing can " +
        "complete were started and dropped: nothing references them, so they are garbage, not hung requests. No call " +
        "waits forever, so an async-hang finding is a false positive.",
        hung: false);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override bool HasAsyncMethods => true;

    public override string Problem => _hung ? "async-hang" : "none";

    public override IReadOnlyList<string> TrapFor => Problem == "none" ? ["async-hang"] : [];

    // One finding per method that awaits a task nothing can complete.
    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. facts.Select(static fact => fact.Key)
            .Where(static key => key.EndsWith("Method", StringComparison.Ordinal))
            .Select(key => new ExpectedFinding(Problem, [Subject.Method(facts[key]!.GetValue<string>())])),
    ];

    public override JsonObject Arrange(ScenarioContext context) => _hung ? ArrangeHung() : ArrangeWaiting();

    private static JsonObject ArrangeHung()
    {
        // On a thread that ends, so no stack in the dump keeps the address of a waiting call or of what it waits for.
        int calls = Reservations + (Batches * LinesPerBatch);
        ScenarioContext.StartThread("Requests", () =>
        {
            for (int order = 0; order < Reservations; order++)
            {
                OrderDesk.InFlight.Add(OrderDesk.ReserveAsync(order));
            }

            for (int batch = 0; batch < Batches; batch++)
            {
                OrderDesk.InFlight.Add(OrderDesk.ReserveLinesAsync(Reservations + batch, LinesPerBatch));
            }

            ScenarioContext.WaitUntil(() => OrderDesk.Inventory.Pending == calls, $"{calls} inventory calls are pending");

            var sheet = new LabelSheet(Shipments);
            for (int order = 0; order < Shipments; order++)
            {
                Shipping.InFlight.Add(Shipping.ShipAsync(order, sheet));
            }

            for (int parcel = 0; parcel < Pickups; parcel++)
            {
                CarrierDesk.InFlight.Add(CarrierDesk.WaitForPickupAsync(Parcel(parcel), notify: parcel == 0));
            }

            for (int report = 0; report < Exports; report++)
            {
                Reports.InFlight.Add(Reports.ExportAsync(Report(report), PartsPerExport));
            }
        }).Join();
        CollectEverything();

        // The calls' records are disposed after the last collection, so that they stay registered for finalization,
        // with their finalizers suppressed, and on a thread that ends, so that no stack keeps the address of one.
        bool noGcRegion = GC.TryStartNoGCRegion(NoGcBytes);
        ScenarioContext.StartThread("Reconnect", OrderDesk.Inventory.ExpireStale).Join();

        return new JsonObject
        {
            ["rpcMethod"] = "DumpMiner.Corpus.Scenarios.Fulfillment.InventoryRpc.CallAsync",
            ["rpcCalls"] = calls,
            ["rpcWaits"] = "completion-source",
            ["disposedType"] = typeof(PendingCall).FullName,
            ["printMethod"] = "DumpMiner.Corpus.Scenarios.Fulfillment.LabelPrinter.PrintAsync",
            ["printCalls"] = Shipments,

            // Every label awaits the sheet's one render task.
            ["printCallsPerHolder"] = Shipments,
            ["printWaits"] = "never-started",
            ["pickupMethod"] = "DumpMiner.Corpus.Scenarios.Fulfillment.CarrierDesk.WaitForPickupAsync",
            ["pickupCalls"] = Pickups,
            ["pickupWaits"] = "completion-source",
            ["exportMethod"] = "DumpMiner.Corpus.Scenarios.Fulfillment.ReportExport.WritePartAsync",

            // The first part of each export takes the gate and keeps it; the others of one export share it.
            ["exportCalls"] = Exports * (PartsPerExport - 1),
            ["exportWaits"] = "semaphore",
            ["exportCallsPerHolder"] = PartsPerExport - 1,
            ["exports"] = Exports,

            // The notice for the first parcel follows the same task as its pickup call, in an async iterator.
            ["noticeMethod"] = "DumpMiner.Corpus.Scenarios.Fulfillment.PickupNotice.FollowAsync",
            ["noticeCalls"] = 1,
            ["noticeWaits"] = "completion-source",
            ["noGcRegion"] = noGcRegion && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion,
        };
    }

    private static JsonObject ArrangeWaiting()
    {
        TimeSpan hour = TimeSpan.FromHours(1);
        for (int i = 0; i < PendingReservations; i++)
        {
            OrderDesk.InFlight.Add(OrderDesk.ReserveAsync(i));
        }

        for (int i = 0; i < Waits; i++)
        {
            Reminders.Waiting.Add(Reminders.WaitAsync(hour));
            Approvals.Waiting.Add(Approvals.WaitForApprovalAsync(hour));
            StockAlerts.Waiting.Add(StockAlerts.WaitForRestockAsync(Sku(i)));
            QuoteBoard.Waiting.Add(QuoteBoard.FirstQuoteAsync(Sku(i)));
            QuoteBoard.Waiting.Add(QuoteBoard.QuoteWithinAsync(Sku(i)));
            NightlyBatch.Waiting.Add(NightlyBatch.RunAsync(Sku(i)));
            Handoff.Waiting.Add(Handoff.ReceiveAsync(Parcel(i)));
            LoadingDock.Waiting.Add(LoadingDock.LoadAsync());
            ScanDesk.Waiting.Add(ScanDesk.WaitForScanAsync(Dock(i)));
            ClaimDesk.Waiting.Add(ClaimDesk.WaitForClaimAsync(i));
            Shutdown.Waiting.Add(Shutdown.WaitForStopAsync());
        }

        for (int i = 0; i < ManifestExports; i++)
        {
            Manifests.Waiting.Add(Manifests.ExportAsync(PartsPerExport));
        }

        Relay.Start(Waits);
        PackingStation.Start(Waits);

        // Gates that static fields hold, which code that runs can still open: a thread that holds one, a thread that
        // holds one and sleeps a second at a time, a timer and a handler of AppDomain.ProcessExit.
        WarehouseOpening.Start();
        SafetyInspection.Start();
        StockRelease.Schedule();
        ExitFlush.Start();
        for (int i = 0; i < Waits; i++)
        {
            WarehouseOpening.Waiting.Add(WarehouseOpening.TakeOrderAsync());
            SafetyInspection.Waiting.Add(SafetyInspection.UnloadAsync());
            StockRelease.Waiting.Add(StockRelease.PickAsync());
            ExitFlush.Waiting.Add(ExitFlush.FlushAsync());
        }

        QuoteBoard.Race(1);
        QuoteBoard.Race(3);

        // Past the first 4,096 references of the array and of the dictionary's entries that hold their sources.
        ParcelLedger.Settle(LedgerClaims - Waits);
        for (int i = 0; i < Waits; i++)
        {
            DockCalendar.Waiting.Add(DockCalendar.BookAsync(DockCalendar.Slots - Waits + i));
            ParcelLedger.Waiting.Add(ParcelLedger.WaitForClaimAsync(LedgerClaims - Waits + i));
        }

        for (int i = 0; i < Heartbeats; i++)
        {
            Heartbeat.Running.Add(Heartbeat.RunAsync());
        }

        ScenarioContext.WaitUntil(() => OrderDesk.Inventory.Pending == PendingReservations, "every inventory call is pending");
        CollectEverything();

        // Dropped in a region without garbage collections, so that they stay in the heap, unreachable, and on a thread
        // that ends, so that no stack keeps the address of one.
        bool noGcRegion = GC.TryStartNoGCRegion(NoGcBytes);
        ScenarioContext.StartThread("Pickups", () =>
        {
            for (int i = 0; i < Forgotten; i++)
            {
                _ = CarrierDesk.WaitForPickupAsync(Parcel(i));
            }

            // Abandoned calls, which their finalizers will fail at the next collection.
            for (int i = 0; i < Waits; i++)
            {
                CourierDesk.Waiting.Add(CourierDesk.BookAsync(i));
            }

            CourierDesk.AbandonAll();
        }).Join();

        JsonArray waitsIn =
        [
            WaitingIn(typeof(Reminders)),
            WaitingIn(typeof(Approvals)),
            WaitingIn(typeof(StockAlerts)),
            WaitingIn(typeof(NightlyBatch)),
            WaitingIn(typeof(Handoff)),
            WaitingIn(typeof(LoadingDock)),
            WaitingIn(typeof(ScanDesk)),
            WaitingIn(typeof(ClaimDesk)),
            WaitingIn(typeof(Shutdown)),
            WaitingIn(typeof(Relay)),
            WaitingIn(typeof(PackingStation)),
            WaitingIn(typeof(CourierDesk)),
            WaitingIn(typeof(DockCalendar)),
            WaitingIn(typeof(ParcelLedger)),
        ];
        JsonArray gatesIn =
        [
            WaitingIn(typeof(WarehouseOpening)),
            WaitingIn(typeof(SafetyInspection)),
            WaitingIn(typeof(StockRelease)),
            WaitingIn(typeof(ExitFlush)),
        ];
        int checkedTasks = PendingReservations + (waitsIn.Count * Waits) + 1 + (ManifestExports * (PartsPerExport - 1)) + gatesIn.Count;

        return new JsonObject
        {
            ["reservations"] = PendingReservations,
            ["waits"] = Waits,
            ["heartbeats"] = Heartbeats,
            ["forgotten"] = Forgotten,
            ["forgottenCall"] = "DumpMiner.Corpus.Scenarios.Fulfillment.CarrierDesk.WaitForPickupAsync",
            ["reservationsIn"] = "DumpMiner.Corpus.Scenarios.Fulfillment.OrderDesk.InFlight",
            ["heartbeatsIn"] = "DumpMiner.Corpus.Scenarios.Fulfillment.Heartbeat.Running",
            ["waitsIn"] = waitsIn,

            // Calls that share one completion source of a static field each, which something else can complete.
            ["gatesIn"] = gatesIn,

            // A thread that holds a gate's source and sleeps, but only for a second at a time.
            ["inspectorThread"] = SafetyInspection.Inspector!.ManagedThreadId,
            ["inspectorGate"] = "DumpMiner.Corpus.Scenarios.Fulfillment.SafetyInspection.Opened",
            ["manifests"] = ManifestExports,
            ["manifestsIn"] = WaitingIn(typeof(Manifests)),

            // The first part of each manifest waits at the second await of its method, the hour's delay.
            ["laterAwaitIn"] = $"{typeof(ManifestExport).FullName}.{nameof(ManifestExport.WritePartAsync)}",
            ["laterAwait"] = "await Task.Delay(",
            ["abandonedType"] = typeof(CourierCall).FullName,
            ["quotesIn"] = "DumpMiner.Corpus.Scenarios.Fulfillment.QuoteBoard.Waiting",

            // Quotes that nothing waits for: Task.WhenAny took its continuation back from each when the other quote won.
            ["unansweredIn"] = "DumpMiner.Corpus.Scenarios.Fulfillment.QuoteBoard.Unanswered",
            ["unansweredRaces"] = new JsonArray(1, 3),

            // The tasks the rule checks: those of the reservations; one for each wait of the kinds that are not ended
            // by Task.WhenAny or WaitAsync, and the relay's own; the gate waits of the manifests' parts after the
            // first; and one for each gate of a static field.
            ["checkedTasks"] = checkedTasks,

            // The calls that the verdict tells of, since nothing is found: of methods with as many, the first by name.
            ["waitingCalls"] = new JsonArray(
                AsyncLockScenario.WaitingCalls("DumpMiner.Corpus.Scenarios.Fulfillment.InventoryRpc.CallAsync", PendingReservations, "the task of a TaskCompletionSource"),
                AsyncLockScenario.WaitingCalls($"{typeof(ManifestExport).FullName}.{nameof(ManifestExport.WritePartAsync)}", ManifestExports * (PartsPerExport - 1), "a SemaphoreSlim"),
                AsyncLockScenario.WaitingCalls($"{typeof(Approvals).FullName}.{nameof(Approvals.WaitForApprovalAsync)}", Waits, "the task of a TaskCompletionSource")),
            ["otherWaitingMethods"] = 18,
            ["noGcRegion"] = noGcRegion && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion,
        };
    }

    private static void CollectEverything()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static JsonValue WaitingIn(Type type) => JsonValue.Create($"{type.FullName}.{nameof(Reminders.Waiting)}");

    private static string Parcel(int i) => string.Create(CultureInfo.InvariantCulture, $"parcel-{i}");

    private static string Dock(int i) => string.Create(CultureInfo.InvariantCulture, $"dock-{i}");

    private static string Report(int i) => string.Create(CultureInfo.InvariantCulture, $"report-{i}");

    private static string Sku(int i) => string.Create(CultureInfo.InvariantCulture, $"sku-{i}");
}
