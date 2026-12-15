// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DumpMiner.Corpus.Scenarios.Fulfillment;

/// <summary>
/// Calls the inventory service over a connection that carries many calls, and matches each reply to its call by ID. The
/// defect: <see cref="ExpireStale"/> disposes and forgets the pending calls without completing them, so their callers
/// wait forever.
/// </summary>
internal sealed class InventoryRpc
{
    private readonly ConcurrentDictionary<int, PendingCall> _pending = new();
    private readonly ConcurrentQueue<string> _outgoing = new();
    private int _lastId;

    public int Pending => _pending.Count;

    public async Task<string> CallAsync(string request)
    {
        int id = Interlocked.Increment(ref _lastId);
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = new PendingCall(request, reply);
        _outgoing.Enqueue($"{id} {request}");
        try
        {
            return await reply.Task.ConfigureAwait(false);
        }
        finally
        {
            if (_pending.TryRemove(id, out PendingCall? call))
            {
                call.Dispose();
            }
        }
    }

    /// <summary>Drops every pending call, as a reconnect does; the service has not answered them.</summary>
    public void ExpireStale()
    {
        foreach (int id in _pending.Keys)
        {
            if (_pending.TryRemove(id, out PendingCall? call))
            {
                call.Dispose();
            }
        }
    }
}

/// <summary>
/// A call waiting for its reply, with its request encoded in native memory for the connection to send. Dispose frees
/// it, and the finalizer frees it if Dispose was not called.
/// </summary>
internal sealed class PendingCall(string request, TaskCompletionSource<string> reply) : IDisposable
{
    private nint _encoded = Marshal.StringToHGlobalUni(request);

    public TaskCompletionSource<string> Reply { get; } = reply;

    public void Dispose()
    {
        Free();
        GC.SuppressFinalize(this);
    }

    ~PendingCall() => Free();

    private void Free() => Marshal.FreeHGlobal(Interlocked.Exchange(ref _encoded, 0));
}

/// <summary>Reserves stock for orders through the inventory service.</summary>
internal static class OrderDesk
{
    public static readonly InventoryRpc Inventory = new();

    /// <summary>The reservations in flight, as a web server keeps the requests it is serving.</summary>
    public static readonly List<Task> InFlight = [];

    public static async Task<bool> ReserveAsync(int order)
    {
        string reply = await Inventory.CallAsync($"reserve order-{order}");
        return reply == "ok";
    }

    /// <summary>Reserves the lines of one order together.</summary>
    public static async Task<int> ReserveLinesAsync(int order, int lines)
    {
        string[] replies = await Task.WhenAll(Enumerable.Range(0, lines).Select(line => Inventory.CallAsync($"reserve order-{order} line-{line}")));
        return replies.Count(static r => r == "ok");
    }
}

/// <summary>
/// A sheet of shipping labels, rendered together. The defect: it creates the task that renders the sheet, and nothing
/// ever starts it, so every print that awaits the sheet waits forever.
/// </summary>
internal sealed class LabelSheet(int labels)
{
    public Task<byte[]> Rendered { get; } = new(() => Render(labels));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte[] Render(int labels) => new byte[64 * labels];
}

/// <summary>Prints a shipping label once the sheet it is on is rendered.</summary>
internal static class LabelPrinter
{
    public static async Task<int> PrintAsync(LabelSheet sheet, string shipment)
    {
        byte[] labels = await sheet.Rendered.ConfigureAwait(false);
        return labels.Length + shipment.Length;
    }
}

/// <summary>Ships orders: prints a label, then hands the parcel over.</summary>
internal static class Shipping
{
    public static readonly List<Task> InFlight = [];

    public static async Task ShipAsync(int order, LabelSheet sheet)
    {
        int bytes = await LabelPrinter.PrintAsync(sheet, $"shipment-{order}");
        GC.KeepAlive(bytes);
    }
}

/// <summary>Watches a carrier's feed for a pickup. Once started, it raises <see cref="PickedUp"/> when the carrier reports one.</summary>
internal sealed class PickupWatcher(string parcel)
{
    public event Action<string>? PickedUp;

    public event Action<string>? Delivered;

    public string Parcel { get; } = parcel;

    public bool Started { get; private set; }

    public void Start() => Started = true;

    public void Report()
    {
        if (Started)
        {
            PickedUp?.Invoke(Parcel);
        }
    }

    public void ReportDelivery()
    {
        if (Started)
        {
            Delivered?.Invoke(Parcel);
        }
    }
}

/// <summary>
/// Waits for carriers to pick parcels up. The defect: <see cref="WaitForPickupAsync"/> subscribes to a new watcher but
/// never starts it, so nothing will ever raise the event that completes the wait.
/// </summary>
internal static class CarrierDesk
{
    public static readonly List<Task> InFlight = [];

    public static async Task<string> WaitForPickupAsync(string parcel, bool notify = false)
    {
        var watcher = new PickupWatcher(parcel);
        var pickedUp = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.PickedUp += carrier => pickedUp.TrySetResult(carrier);
        if (notify)
        {
            var delivered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Delivered += carrier => delivered.TrySetResult(carrier);
            PickupNotice.InFlight.Add(PickupNotice.SendAsync(PickupNotice.FollowAsync(parcel, pickedUp.Task, delivered.Task)));
        }

        string carrier = await pickedUp.Task.ConfigureAwait(false);
        GC.KeepAlive(watcher);
        return carrier;
    }
}

/// <summary>
/// Writes the parts of one report export, one part at a time. The defect: a part that fails to render returns without
/// releasing the gate, so the parts after it wait for the gate forever.
/// </summary>
internal sealed class ReportExport(string report)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string Report { get; } = report;

    public int Written { get; private set; }

    public async Task<int> WritePartAsync(int part)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        if (Render(part) is not { } bytes)
        {
            return 0;
        }

        Written += bytes.Length;
        _gate.Release();
        return bytes.Length;
    }

    // The first part needs the report's header, which is missing.
    private byte[]? Render(int part) => part == 0 ? null : new byte[64 + Report.Length];
}

/// <summary>Exports reports, each in parts that it writes together.</summary>
internal static class Reports
{
    public static readonly List<Task> InFlight = [];

    public static async Task<int> ExportAsync(string report, int parts)
    {
        var export = new ReportExport(report);
        int[] written = await Task.WhenAll(Enumerable.Range(0, parts).Select(export.WritePartAsync)).ConfigureAwait(false);
        return written.Sum();
    }
}

/// <summary>Tells a customer how the pickup and delivery of their parcel go, as it follows them.</summary>
internal static class PickupNotice
{
    public static readonly List<Task> InFlight = [];

    public static async Task<int> SendAsync(IAsyncEnumerable<string> updates)
    {
        int sent = 0;
        await foreach (string update in updates.ConfigureAwait(false))
        {
            sent += update.Length;
        }

        return sent;
    }

    public static async IAsyncEnumerable<string> FollowAsync(string parcel, Task<string> pickup, Task<string> delivery)
    {
        yield return $"{parcel} waits for a carrier";
        string[] carriers = await Task.WhenAll(pickup, delivery).ConfigureAwait(false);
        yield return $"{parcel} was picked up by {carriers[0]} and delivered by {carriers[1]}";
    }
}

/// <summary>Waits until a reminder is due: a timer completes the wait.</summary>
internal static class Reminders
{
    public static readonly List<Task> Waiting = [];

    public static async Task WaitAsync(TimeSpan due)
    {
        var elapsed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timer = new System.Threading.Timer(_ => elapsed.TrySetResult(), null, due, Timeout.InfiniteTimeSpan);
        await elapsed.Task.ConfigureAwait(false);
    }
}

/// <summary>Waits for an approval that nobody gives: the wait times out and completes with false.</summary>
internal static class Approvals
{
    public static readonly List<Task> Waiting = [];

    public static async Task<bool> WaitForApprovalAsync(TimeSpan timeout)
    {
        var approved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var expiry = new CancellationTokenSource(timeout);
        using CancellationTokenRegistration registration = expiry.Token.Register(() => approved.TrySetResult(false));
        return await approved.Task.ConfigureAwait(false);
    }
}

/// <summary>Background loops that wait until the process exits, by design.</summary>
internal static class Heartbeat
{
    public static readonly List<Task> Running = [];

    public static async Task RunAsync() => await Task.Delay(Timeout.Infinite).ConfigureAwait(false);
}

/// <summary>An alert that completes when a product is back in stock.</summary>
internal sealed class StockAlert(string sku)
{
    private readonly TaskCompletionSource<int> _restocked = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Sku { get; } = sku;

    public Task<int> Restocked => _restocked.Task;

    public void Notify(int quantity) => _restocked.TrySetResult(quantity);
}

/// <summary>Notifies stock alerts, which it holds weakly so that an alert nobody waits for can be collected.</summary>
internal static class StockAlerts
{
    private static readonly List<WeakReference<StockAlert>> Subscribers = [];

    public static readonly List<Task> Waiting = [];

    public static async Task<int> WaitForRestockAsync(string sku)
    {
        var alert = new StockAlert(sku);
        lock (Subscribers)
        {
            Subscribers.Add(new WeakReference<StockAlert>(alert));
        }

        int quantity = await alert.Restocked.ConfigureAwait(false);
        GC.KeepAlive(alert);
        return quantity;
    }
}

/// <summary>Asks two suppliers for a quote and takes the first answer, or gives up after an hour.</summary>
internal static class QuoteBoard
{
    public static readonly List<Task> Waiting = [];

    /// <summary>Quotes that lost every race they were in, still pending.</summary>
    public static readonly List<TaskCompletionSource<decimal>> Unanswered = [];

    /// <summary>
    /// Races a quote that never answers against <paramref name="races"/> quotes that do, one at a time. Each race that
    /// ends takes its continuation back from the quote that lost: one race leaves it an empty list of continuations, and
    /// more leave the list's slots empty.
    /// </summary>
    public static void Race(int races)
    {
        var lost = new TaskCompletionSource<decimal>();
        Unanswered.Add(lost);
        for (int i = 0; i < races; i++)
        {
            var answered = new TaskCompletionSource<decimal>();
            _ = Task.WhenAny(answered.Task, lost.Task);
            answered.SetResult(i);
        }
    }

    public static async Task<bool> FirstQuoteAsync(string sku)
    {
        var first = new TaskCompletionSource<decimal>();
        var second = new TaskCompletionSource<decimal>();
        using var giveUp = new CancellationTokenSource();
        Task answered = await Task.WhenAny(first.Task, second.Task, Task.Delay(TimeSpan.FromHours(1), giveUp.Token)).ConfigureAwait(false);
        await giveUp.CancelAsync().ConfigureAwait(false);
        return answered != first.Task || sku.Length > 0;
    }

    public static async Task<decimal> QuoteWithinAsync(string sku)
    {
        var quote = new TaskCompletionSource<decimal>();
        decimal price = await quote.Task.WaitAsync(TimeSpan.FromHours(1)).ConfigureAwait(false);
        return price + sku.Length;
    }
}

/// <summary>Queues the nightly jobs; the scheduler starts them all at night.</summary>
internal static class NightlyBatch
{
    public static readonly List<Task> Queued = [];

    public static readonly List<Task> Waiting = [];

    public static async Task<int> RunAsync(string job)
    {
        var work = new Task<int>(() => job.Length);
        lock (Queued)
        {
            Queued.Add(work);
        }

        return await work.ConfigureAwait(false);
    }
}

/// <summary>Hands a parcel from one async call to another, which delivers it later.</summary>
internal static class Handoff
{
    public static readonly List<Task> Waiting = [];

    public static async Task<string> ReceiveAsync(string parcel)
    {
        var delivered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = DeliverLaterAsync(delivered, parcel);
        string received = await delivered.Task.ConfigureAwait(false);
        GC.KeepAlive(delivered);
        return received;
    }

    private static async Task DeliverLaterAsync(TaskCompletionSource<string> delivered, string parcel)
    {
        await Task.Delay(TimeSpan.FromHours(1)).ConfigureAwait(false);
        delivered.TrySetResult(parcel);
    }
}

/// <summary>Lets one shipment at a time through the loading dock; the dock is busy, so the others wait.</summary>
internal static class LoadingDock
{
    private static readonly SemaphoreSlim Dock = new(0, 1);

    public static readonly List<Task> Waiting = [];

    public static async Task LoadAsync()
    {
        await Dock.WaitAsync().ConfigureAwait(false);
        Dock.Release();
    }
}

/// <summary>A barcode scanner that native code drives: the driver holds it through a GC handle and reports scans to it.</summary>
internal sealed class Scanner(string dock)
{
    public event Action<string>? Scanned;

    public string Dock { get; } = dock;

    public void Report(string code) => Scanned?.Invoke(code);
}

/// <summary>Registers scanners with the native driver, which holds each one through a strong GC handle until it is unplugged.</summary>
internal static class ScannerDriver
{
    private static readonly List<nint> Handles = [];

    public static void Register(Scanner scanner)
    {
        lock (Handles)
        {
            Handles.Add(GCHandle.ToIntPtr(GCHandle.Alloc(scanner)));
        }
    }
}

/// <summary>Waits for a parcel to be scanned at a dock.</summary>
internal static class ScanDesk
{
    public static readonly List<Task> Waiting = [];

    public static async Task<string> WaitForScanAsync(string dock)
    {
        var scanner = new Scanner(dock);
        var scanned = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        scanner.Scanned += code => scanned.TrySetResult(code);
        ScannerDriver.Register(scanner);
        string code = await scanned.Task.ConfigureAwait(false);
        GC.KeepAlive(scanner);
        return code;
    }
}

/// <summary>A claim ticket that only the call waiting for its claim holds.</summary>
internal sealed class ClaimTicket(int id)
{
    public int Id { get; } = id;
}

/// <summary>Keeps the open claims by ticket, weakly, and settles them all when a sweep runs.</summary>
internal static class ClaimDesk
{
    private static readonly ConditionalWeakTable<ClaimTicket, TaskCompletionSource<int>> Open = new();

    public static readonly List<Task> Waiting = [];

    public static async Task<int> WaitForClaimAsync(int id)
    {
        var ticket = new ClaimTicket(id);
        var settled = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Open.Add(ticket, settled);
        int amount = await settled.Task.ConfigureAwait(false);
        GC.KeepAlive(ticket);
        return amount;
    }

    public static void SettleAll()
    {
        foreach ((ClaimTicket ticket, TaskCompletionSource<int> settled) in Open)
        {
            settled.TrySetResult(ticket.Id);
        }
    }
}

/// <summary>
/// The packing station's own thread: it keeps the calls waiting for a packing slot in a thread-static list, and lets
/// them all in when the station opens.
/// </summary>
internal static class PackingStation
{
    [ThreadStatic]
    private static List<TaskCompletionSource>? t_waiting;

    private static readonly ManualResetEventSlim Queued = new();
    private static readonly ManualResetEventSlim Opened = new();

    public static readonly List<Task> Waiting = [];

    /// <summary>Starts the station's thread, which queues <paramref name="calls"/> calls and waits until it opens.</summary>
    public static void Start(int calls)
    {
        var thread = new Thread(() =>
        {
            for (int i = 0; i < calls; i++)
            {
                Waiting.Add(WaitForSlotAsync());
            }

            Queued.Set();
            Opened.Wait();
            foreach (TaskCompletionSource slot in t_waiting ?? [])
            {
                slot.TrySetResult();
            }
        })
        {
            IsBackground = true,
            Name = "Packing",
        };
        thread.Start();
        Queued.Wait();
    }

    public static void Open() => Opened.Set();

    private static async Task WaitForSlotAsync()
    {
        var slot = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        (t_waiting ??= []).Add(slot);
        await slot.Task.ConfigureAwait(false);
    }
}

/// <summary>A call to a courier. Abandoning it fails it: its finalizer completes the reply with an error.</summary>
internal sealed class CourierCall
{
    public TaskCompletionSource<string> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    ~CourierCall() => Reply.TrySetException(new ObjectDisposedException(nameof(CourierCall), "The call was abandoned."));
}

/// <summary>Books couriers. Calls that are abandoned fail when the garbage collector finalizes them.</summary>
internal static class CourierDesk
{
    private static readonly Dictionary<int, CourierCall> Pending = [];

    public static readonly List<Task> Waiting = [];

    public static async Task<string> BookAsync(int id) => await Register(id).Reply.Task.ConfigureAwait(false);

    public static void AbandonAll() => Pending.Clear();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static CourierCall Register(int id)
    {
        var call = new CourierCall();
        Pending[id] = call;
        return call;
    }
}

/// <summary>Writes the parts of a shipping manifest one at a time; the first part holds the gate while it waits an hour for the carrier.</summary>
internal sealed class ManifestExport
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<int> WritePartAsync(int part)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (part == 0)
            {
                await Task.Delay(TimeSpan.FromHours(1)).ConfigureAwait(false);
            }

            return part;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>Exports shipping manifests, each in parts that it writes together.</summary>
internal static class Manifests
{
    public static readonly List<Task> Waiting = [];

    public static async Task<int> ExportAsync(int parts)
    {
        var export = new ManifestExport();
        int[] written = await Task.WhenAll(Enumerable.Range(0, parts).Select(export.WritePartAsync)).ConfigureAwait(false);
        return written.Sum();
    }
}

/// <summary>Waits until the warehouse stops, through a token linked to the warehouse's own stopping token.</summary>
internal static class Shutdown
{
    private static readonly CancellationTokenSource Stopping = new();

    public static readonly List<Task> Waiting = [];

    public static async Task WaitForStopAsync()
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(Stopping.Token);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration registration = linked.Token.Register(() => stopped.TrySetResult());
        await stopped.Task.ConfigureAwait(false);
    }

    public static void Stop() => Stopping.Cancel();
}

/// <summary>
/// Passes the carriers' next message on to the calls that wait for it: the relay waits for the message, then hands it to
/// every receiver. Only the relay holds the receivers' completion sources, and only the carriers' thread, which waits for
/// the message, holds the relay's.
/// </summary>
internal static class Relay
{
    private static readonly ManualResetEventSlim Listening = new();
    private static readonly ManualResetEventSlim Arrived = new();

    public static readonly List<Task> Waiting = [];

    /// <summary>The relay's call, which a static field holds directly.</summary>
    public static Task? Running { get; private set; }

    /// <summary>Starts the carriers' thread, which starts the relay for <paramref name="receivers"/> receivers and waits for the next message.</summary>
    public static void Start(int receivers)
    {
        var thread = new Thread(() =>
        {
            var next = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Running = StartRelay(next.Task, receivers);
            Listening.Set();
            Arrived.Wait();
            next.TrySetResult("picked up");
        })
        {
            IsBackground = true,
            Name = "Carriers",
        };
        thread.Start();
        Listening.Wait();
    }

    public static void Deliver() => Arrived.Set();

    // In a frame of its own, so the carriers' thread keeps no reference to the receivers' completion sources.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task StartRelay(Task<string> next, int receivers)
    {
        List<TaskCompletionSource<string>> delivered = [];
        for (int i = 0; i < receivers; i++)
        {
            var message = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            delivered.Add(message);
            Waiting.Add(ReceiveAsync(message));
        }

        return RelayAsync(next, delivered);
    }

    private static async Task<string> ReceiveAsync(TaskCompletionSource<string> message) => await message.Task.ConfigureAwait(false);

    private static async Task RelayAsync(Task<string> next, List<TaskCompletionSource<string>> receivers)
    {
        string message = await next.ConfigureAwait(false);
        foreach (TaskCompletionSource<string> receiver in receivers)
        {
            receiver.TrySetResult(message);
        }
    }
}

/// <summary>
/// Books trucks into the dock's slots for the next weeks. Each booking waits for a completion source that the calendar
/// keeps in the booking's slot, near the end of a long array, and completes when the truck arrives.
/// </summary>
internal static class DockCalendar
{
    public const int Slots = 5_000;

    private static readonly TaskCompletionSource<int>?[] Bookings = new TaskCompletionSource<int>?[Slots];

    public static readonly List<Task> Waiting = [];

    public static async Task<int> BookAsync(int slot)
    {
        var arrived = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Bookings[slot] = arrived;
        return await arrived.Task.ConfigureAwait(false);
    }

    public static void Arrive(int slot, int truck) => Bookings[slot]?.TrySetResult(truck);
}

/// <summary>
/// Keeps a completion source for every parcel claim, settled or not, in one dictionary. The open claims are the latest,
/// so their entries come after the thousands of settled ones.
/// </summary>
internal static class ParcelLedger
{
    private static readonly Dictionary<int, TaskCompletionSource<string>> Claims = [];

    public static readonly List<Task> Waiting = [];

    public static void Settle(int claims)
    {
        for (int claim = 0; claim < claims; claim++)
        {
            var settled = new TaskCompletionSource<string>();
            settled.SetResult("settled");
            Claims.Add(claim, settled);
        }
    }

    public static async Task<string> WaitForClaimAsync(int claim)
    {
        var claimed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Claims.Add(claim, claimed);
        return await claimed.Task.ConfigureAwait(false);
    }

    public static void Close(int claim, string result) => Claims[claim].TrySetResult(result);
}

/// <summary>
/// Takes orders before the warehouse opens: each waits for the opening, which a thread of its own runs. The thread holds
/// the completion source while it waits for the first delivery, and completes it then.
/// </summary>
internal static class WarehouseOpening
{
    private static readonly TaskCompletionSource Opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly ManualResetEventSlim Opening = new();
    private static readonly ManualResetEventSlim FirstDelivery = new();

    public static readonly List<Task> Waiting = [];

    public static void Start()
    {
        var thread = new Thread(() => Open(Opened))
        {
            IsBackground = true,
            Name = "Opening",
        };
        thread.Start();
        Opening.Wait();
    }

    public static async Task TakeOrderAsync() => await Opened.Task.ConfigureAwait(false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Open(TaskCompletionSource opened)
    {
        Opening.Set();
        FirstDelivery.Wait();
        opened.TrySetResult();
    }
}

/// <summary>
/// Opens the loading bay once a safety inspection passes, which a thread that holds the completion source checks every
/// second: each unload waits for the bay. The thread sleeps, but for a second at a time, so it can still open the bay.
/// </summary>
internal static class SafetyInspection
{
    private static readonly TaskCompletionSource Opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly ManualResetEventSlim Checking = new();
    private static readonly ManualResetEventSlim Passed = new();

    public static readonly List<Task> Waiting = [];

    /// <summary>The thread that checks the inspection and opens the bay.</summary>
    public static Thread? Inspector { get; private set; }

    public static void Start()
    {
        Inspector = new Thread(() => OpenWhenPassed(Opened))
        {
            IsBackground = true,
            Name = "Safety inspector",
        };
        Inspector.Start();
        Checking.Wait();
    }

    public static async Task UnloadAsync() => await Opened.Task.ConfigureAwait(false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void OpenWhenPassed(TaskCompletionSource opened)
    {
        Checking.Set();
        while (!Passed.IsSet)
        {
            Thread.Sleep(1000);
        }

        opened.TrySetResult();
    }
}

/// <summary>Holds stock until a release that a timer makes in an hour: each pick waits for the release.</summary>
internal static class StockRelease
{
    private static readonly TaskCompletionSource Released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static readonly List<Task> Waiting = [];

    /// <summary>The timer that releases the stock; its state is the completion source.</summary>
    public static System.Threading.Timer? Releaser { get; private set; }

    public static void Schedule() =>
        Releaser = new System.Threading.Timer(static state => ((TaskCompletionSource)state!).TrySetResult(), Released, TimeSpan.FromHours(1), Timeout.InfiniteTimeSpan);

    public static async Task PickAsync() => await Released.Task.ConfigureAwait(false);
}

/// <summary>Flushes the outbox when the process exits: each flush waits for a handler of <c>AppDomain.ProcessExit</c>.</summary>
internal static class ExitFlush
{
    private static readonly TaskCompletionSource Exiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static readonly List<Task> Waiting = [];

    public static void Start() => CompleteOnExit(Exiting);

    public static async Task FlushAsync() => await Exiting.Task.ConfigureAwait(false);

    private static void CompleteOnExit(TaskCompletionSource exiting) => AppDomain.CurrentDomain.ProcessExit += (_, _) => exiting.TrySetResult();
}
