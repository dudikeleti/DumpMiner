// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Timers;

namespace DumpMiner.Corpus.Scenarios.Monitoring;

/// <summary>
/// The link to a payment terminal, which it pings on a timer of <see cref="TimeProvider"/>. The defect: connecting again
/// puts a new timer over the running one, so closing the link stops only the last.
/// </summary>
internal sealed class TerminalLink(string terminal) : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(45);

    private ITimer? _ping;

    public string Terminal => terminal;

    public int Pings { get; private set; }

    public void Connect() => _ping = TimeProvider.System.CreateTimer(static link => ((TerminalLink)link!).Ping(), this, Interval, Interval);

    public void Dispose() => _ping?.Dispose();

    private void Ping() => Pings++;
}

/// <summary>Draws a patient's trend line every 30 seconds from an Rx interval. The defect: it drops what ends the subscription.</summary>
internal sealed class TrendLine
{
    public TrendLine(string patient)
    {
        Patient = patient;
        _ = Observable.Interval(TimeSpan.FromSeconds(30)).Select(static tick => tick + 1).Subscribe(Draw);
    }

    public string Patient { get; }

    public long Points { get; private set; }

    private void Draw(long points) => Points = points;
}

/// <summary>
/// Fetches a mailbox, then sets its timer, which fires once, to fetch it again: no fetch starts while another one runs.
/// The defect is that of <see cref="PriceWatcher"/>, that it is dropped without being disposed.
/// </summary>
internal sealed class MailFetcher : IDisposable
{
    private readonly System.Threading.Timer _next;

    public MailFetcher(string mailbox)
    {
        Mailbox = mailbox;
        _next = new System.Threading.Timer(Fetch, null, TimeSpan.FromMinutes(3), Timeout.InfiniteTimeSpan);
    }

    public string Mailbox { get; }

    public int Fetches { get; private set; }

    public void Dispose() => _next.Dispose();

    private void Fetch(object? state)
    {
        try
        {
            Fetches++;
        }
        finally
        {
            FetchLater();
        }
    }

    private void FetchLater() => _next.Change(TimeSpan.FromMinutes(3), Timeout.InfiniteTimeSpan);
}

/// <summary>Reads a turnstile's counter, then starts its timer again, which does not repeat by itself.</summary>
internal sealed class TurnstileCounter
{
    private readonly System.Timers.Timer _read = new(TimeSpan.FromMinutes(4)) { AutoReset = false };

    public TurnstileCounter(string gate)
    {
        Gate = gate;
        _read.Elapsed += OnRead;
        _read.Start();
    }

    public string Gate { get; }

    public int Reads { get; private set; }

    private void OnRead(object? sender, ElapsedEventArgs e)
    {
        Reads++;
        ((System.Timers.Timer)sender!).Start();
    }
}

/// <summary>
/// Watches a pump on three timers, two of which measure. It keeps their callback in a field, and its log references it, so
/// more than its timers reference it, but nothing in use does.
/// </summary>
internal sealed class PumpMonitor
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);

    private readonly TimerCallback _measure;
    private readonly System.Threading.Timer[] _timers;

    public PumpMonitor(string pump)
    {
        Pump = pump;
        Log = new PumpLog(this);
        _measure = Measure;
        _timers = [new(_measure, "flow", Interval, Interval), new(_measure, "pressure", Interval, Interval), new(Report, null, Interval, Interval)];
    }

    public string Pump { get; }

    public PumpLog Log { get; }

    public int Timers => _timers.Length;

    private void Measure(object? what) => Log.Lines++;

    private void Report(object? state) => Log.Lines = 0;
}

/// <summary>What a <see cref="PumpMonitor"/> measured.</summary>
internal sealed class PumpLog(PumpMonitor monitor)
{
    public string Pump => monitor.Pump;

    public int Lines { get; set; }
}

/// <summary>Refreshes a screen's departures in a loop on a <see cref="PeriodicTimer"/>, which nothing ends when the screen is closed.</summary>
internal sealed class GateScreen(string gate)
{
    private readonly PeriodicTimer _tick = new(TimeSpan.FromMinutes(1));

    public string Gate => gate;

    public int Refreshes { get; private set; }

    public void Show() => _ = KeepCurrentAsync();

    private async Task KeepCurrentAsync()
    {
        while (await _tick.WaitForNextTickAsync())
        {
            Refreshes++;
        }
    }
}

/// <summary>Checks a parcel in a loop with a delay. The delay is in a method that the loop calls and that awaits it.</summary>
internal sealed class ParcelPoll(string parcel)
{
    public string Parcel => parcel;

    public int Checks { get; private set; }

    public bool Delivered { get; private set; }

    public void Start() => _ = PollAsync();

    private static async Task PauseAsync() => await Task.Delay(TimeSpan.FromMinutes(2));

    private async Task PollAsync()
    {
        while (!Delivered)
        {
            Checks++;
            await PauseAsync();
        }
    }
}

/// <summary>Tells who is in a chat every minute, from a lambda on the thread pool.</summary>
internal sealed class ChatPresence(string room)
{
    public string Room => room;

    public int Updates { get; private set; }

    public void Start() => Task.Run(async () =>
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
            Updates++;
        }
    });
}

/// <summary>A sensor that a static method reads in a loop.</summary>
internal sealed class SensorFeed(string sensor)
{
    public string Sensor => sensor;

    public int Readings { get; private set; }

    public static async void Follow(SensorFeed feed)
    {
        using var tick = new PeriodicTimer(TimeSpan.FromMinutes(2));
        while (await tick.WaitForNextTickAsync())
        {
            feed.Readings++;
        }
    }
}

/// <summary>Checks an endpoint in a loop for as long as <see cref="ProbeHost"/> runs, which awaits the loops of all its probes.</summary>
internal sealed class EndpointProbe(string endpoint)
{
    public string Endpoint => endpoint;

    public int Checks { get; private set; }

    public async Task RunAsync()
    {
        using var tick = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await tick.WaitForNextTickAsync())
        {
            Checks++;
        }
    }
}

/// <summary>Runs probes and awaits them; it keeps only the task of its own run.</summary>
internal static class ProbeHost
{
    public static Task? Running { get; private set; }

    public static void Start(int probes) =>
        Running = RunAsync(Enumerable.Range(0, probes).Select(static i => new EndpointProbe($"https://service-{i}.example/health")));

    private static async Task RunAsync(IEnumerable<EndpointProbe> probes) => await Task.WhenAll(probes.Select(static p => p.RunAsync()));
}

/// <summary>Watches a mailbox in a loop, whose task <see cref="Backgrounds"/> keeps to await it at shutdown.</summary>
internal sealed class MailboxWatch(string mailbox)
{
    public string Mailbox => mailbox;

    public int Checks { get; private set; }

    public void Start() => Backgrounds.Loops.Add(WatchAsync());

    private async Task WatchAsync()
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
            Checks++;
        }
    }
}

/// <summary>What the program ends when it stops.</summary>
internal static class Backgrounds
{
    public static readonly List<Task> Loops = [];

    public static readonly List<ITimer> Timers = [];

    public static readonly CompositeDisposable Subscriptions = [];
}

/// <summary>Asks in a loop whether an export is ready, and then completes the task that the request for it awaits.</summary>
internal sealed class ExportPoll(string export)
{
    private readonly TaskCompletionSource<string> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Asked { get; private set; }

    /// <summary>A request that waits for an export: nothing but the poll leads to it, and the poll ends with it.</summary>
    public static async Task<int> RequestAsync(string export)
    {
        var poll = new ExportPoll(export);
        _ = poll.PollAsync();
        return (await poll._ready.Task).Length;
    }

    private async Task PollAsync()
    {
        while (Asked < 1_000_000)
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
            Asked++;
        }

        _ready.SetResult(export);
    }
}

/// <summary>Shows a camera's picture on a timer that <see cref="Backgrounds"/> keeps and can stop.</summary>
internal sealed class CameraView
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(50);

    public CameraView(string camera)
    {
        Camera = camera;
        Backgrounds.Timers.Add(TimeProvider.System.CreateTimer(Refresh, null, Interval, Interval));
    }

    public string Camera { get; }

    public int Pictures { get; private set; }

    private void Refresh(object? state) => Pictures++;
}

/// <summary>Draws a machine's load from an Rx interval, whose subscription <see cref="Backgrounds"/> keeps and can end.</summary>
internal sealed class LoadLine
{
    public LoadLine(string machine)
    {
        Machine = machine;
        Backgrounds.Subscriptions.Add(Observable.Interval(TimeSpan.FromSeconds(40)).Subscribe(Draw));
    }

    public string Machine { get; }

    public long Points { get; private set; }

    private void Draw(long points) => Points = points;
}

/// <summary>Sends a receipt after an hour, once: the delay is in a loop that ended, so nothing of it comes again.</summary>
internal sealed class ReceiptMail(string customer)
{
    public string Customer => customer;

    public int Lines { get; private set; }

    public void SendLater() => _ = SendAsync();

    private async Task SendAsync()
    {
        for (int i = 0; i < 3; i++)
        {
            await Task.CompletedTask;
            Lines++;
        }

        await Task.Delay(TimeSpan.FromHours(1));
        Lines = 0;
    }
}

/// <summary>
/// Gives a player who lost the connection an hour to come back. The timer fires once, and then ends the seat. Only
/// <see cref="Renew"/>, which the timer does not call, sets it again.
/// </summary>
internal sealed class SeatLease
{
    private readonly System.Threading.Timer _expire;

    public SeatLease(string player)
    {
        Player = player;
        _expire = new System.Threading.Timer(Expire, null, TimeSpan.FromHours(1), Timeout.InfiniteTimeSpan);
    }

    public string Player { get; }

    public bool Expired { get; private set; }

    public void Renew() => _expire.Change(TimeSpan.FromHours(1), Timeout.InfiniteTimeSpan);

    private void Expire(object? state)
    {
        Expired = true;
        _expire.Change(Timeout.Infinite, Timeout.Infinite);
    }
}
