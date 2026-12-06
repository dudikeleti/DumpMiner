// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Timers;

namespace DumpMiner.Corpus.Scenarios.Monitoring;

/// <summary>Refreshes the price of one stock symbol every minute, on a <see cref="System.Threading.Timer"/>.</summary>
internal sealed class PriceWatcher : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly System.Threading.Timer _refresh;

    public PriceWatcher(string symbol)
    {
        Symbol = symbol;
        _refresh = new System.Threading.Timer(Refresh, null, Interval, Interval);
    }

    public string Symbol { get; }

    public decimal LastPrice { get; private set; }

    public void Dispose() => _refresh.Dispose();

    private void Refresh(object? state) => LastPrice++;
}

/// <summary>Checks every 30 seconds whether a user session went idle, on a <see cref="System.Timers.Timer"/>.</summary>
internal sealed class IdleSessionMonitor : IDisposable
{
    private readonly System.Timers.Timer _idleCheck = new(TimeSpan.FromSeconds(30));

    public IdleSessionMonitor(string sessionId)
    {
        SessionId = sessionId;
        _idleCheck.Elapsed += OnIdleCheck;
        _idleCheck.Start();
    }

    public string SessionId { get; }

    public int Checks { get; private set; }

    public void Dispose() => _idleCheck.Dispose();

    private void OnIdleCheck(object? sender, ElapsedEventArgs e) => Checks++;
}

/// <summary>Checks an endpoint's health every 15 seconds, from a lambda that captures the probe.</summary>
internal sealed class HealthProbe : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    private System.Threading.Timer? _check;

    private HealthProbe(string endpoint) => Endpoint = endpoint;

    public string Endpoint { get; }

    public int Checks { get; private set; }

    public static HealthProbe Start(string endpoint)
    {
        var probe = new HealthProbe(endpoint);
        probe._check = new System.Threading.Timer(_ => probe.Checks++, null, Interval, Interval);
        return probe;
    }

    public void Dispose() => _check?.Dispose();
}

/// <summary>
/// Flushes buffered audit entries every 10 seconds. It subscribes to a <see cref="System.Timers.Timer"/> that it does
/// not keep, so nothing can stop the timer.
/// </summary>
internal sealed class AuditFlusher
{
    public AuditFlusher(string stream)
    {
        Stream = stream;
        var timer = new System.Timers.Timer(TimeSpan.FromSeconds(10));
        timer.Elapsed += OnFlush;
        timer.Start();
    }

    public string Stream { get; }

    public int Flushes { get; private set; }

    private void OnFlush(object? sender, ElapsedEventArgs e) => Flushes++;
}

/// <summary>Runs an action every interval, on a timer whose callback is a lambda that captured the action.</summary>
internal static class Ticker
{
    public static System.Threading.Timer Every(TimeSpan interval, Action work) => new(_ => work(), null, interval, interval);
}

/// <summary>Blinks a status badge every second, on a timer from <see cref="Ticker.Every"/>.</summary>
internal sealed class StatusBadge : IDisposable
{
    private readonly System.Threading.Timer _blink;

    public StatusBadge(string label)
    {
        Label = label;
        _blink = Ticker.Every(TimeSpan.FromSeconds(1), Blink);
    }

    public string Label { get; }

    public bool Lit { get; private set; }

    public void Dispose() => _blink.Dispose();

    private void Blink() => Lit = !Lit;
}

/// <summary>Sends a session's heartbeat every 30 seconds, from a static method that gets the heartbeat as the timer's state.</summary>
internal sealed class SessionHeartbeat : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private readonly System.Threading.Timer _beat;

    public SessionHeartbeat(string session)
    {
        Session = session;
        _beat = new System.Threading.Timer(Beat, this, Interval, Interval);
    }

    public string Session { get; }

    public int Beats { get; private set; }

    public void Dispose() => _beat.Dispose();

    private static void Beat(object? state) => ((SessionHeartbeat)state!).Beats++;
}

/// <summary>
/// Retries failed deliveries every 15 seconds, on a <see cref="System.Timers.Timer"/> that it does not keep, whose
/// handler is a lambda that captures the queue and a label.
/// </summary>
internal sealed class RetryQueue
{
    public RetryQueue(string name)
    {
        Name = name;
        string label = string.Concat("retry:", name);
        var timer = new System.Timers.Timer(TimeSpan.FromSeconds(15));
        timer.Elapsed += (_, _) => Retry(label);
        timer.Start();
    }

    public string Name { get; }

    public int Retries { get; private set; }

    private void Retry(string label) => Retries += label.Length > 0 ? 1 : 0;
}

/// <summary>
/// Follows log files, each on a <see cref="System.Timers.Timer"/> that it does not keep, whose handler is a lambda that
/// captures the tailer and the file's path.
/// </summary>
internal sealed class LogTailer
{
    public int Reads { get; private set; }

    public void Follow(string path)
    {
        var timer = new System.Timers.Timer(TimeSpan.FromSeconds(5));
        timer.Elapsed += (_, _) => Read(path);
        timer.Start();
    }

    private void Read(string path) => Reads += path.Length > 0 ? 1 : 0;
}

/// <summary>
/// Cleans up a target every 10 minutes on a timer that it keeps, and that <see cref="TimerRegistry"/> also keeps so it
/// can stop every timer at shutdown.
/// </summary>
internal sealed class CleanupJob
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    private readonly System.Threading.Timer _timer;

    public CleanupJob(string target)
    {
        Target = target;
        _timer = new System.Threading.Timer(Run, null, Interval, Interval);
        TimerRegistry.Timers.Add(_timer);
    }

    public string Target { get; }

    public int Runs { get; private set; }

    private void Run(object? state) => Runs++;
}

/// <summary>Every timer of the application, so that shutdown can stop them all.</summary>
internal static class TimerRegistry
{
    public static readonly List<System.Threading.Timer> Timers = [];
}

/// <summary>
/// Flushes a topic's messages every 30 seconds on a timer that it keeps, and publishes the timer's callback on
/// <see cref="MessageBus"/>, which keeps the callback, and through it the relay.
/// </summary>
internal sealed class MessageRelay
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private readonly System.Threading.Timer _flush;

    public MessageRelay(string topic)
    {
        Topic = topic;
        TimerCallback flush = Flush;
        MessageBus.Callbacks.Add(flush);
        _flush = new System.Threading.Timer(flush, null, Interval, Interval);
    }

    public string Topic { get; }

    public int Flushes { get; private set; }

    private void Flush(object? state) => Flushes++;
}

/// <summary>Callbacks that other components can invoke.</summary>
internal static class MessageBus
{
    public static readonly List<TimerCallback> Callbacks = [];
}

/// <summary>A connection to a server that pings it every 20 seconds, from a lambda that captures the connection.</summary>
internal sealed class ServerConnection : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);

    private System.Threading.Timer? _keepAlive;

    private ServerConnection(string server) => Server = server;

    public string Server { get; }

    public int Pings { get; private set; }

    public static ServerConnection Open(string server)
    {
        var connection = new ServerConnection(server);
        connection._keepAlive = new System.Threading.Timer(_ => connection.Pings++, null, Interval, Interval);
        return connection;
    }

    public void Dispose() => _keepAlive?.Dispose();
}

/// <summary>A report that a <see cref="ReportScheduler"/> builds every hour.</summary>
internal sealed class ReportJob(string name)
{
    public string Name => name;

    public int Runs { get; private set; }

    public void Run(object? state) => Runs++;
}

/// <summary>A folder that a <see cref="SyncService"/> synchronizes every five minutes.</summary>
internal sealed class FolderSync(string folder)
{
    public string Folder => folder;

    public int Syncs { get; private set; }

    public void OnSync(object? sender, ElapsedEventArgs e) => Syncs++;
}

/// <summary>Polls many feeds, each on a timer of its own, and all of the timers call one method of the reader.</summary>
internal sealed class FeedReader : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);

    private readonly List<System.Threading.Timer> _polls = [];

    public FeedReader(int feeds)
    {
        TimerCallback poll = Poll;
        for (int i = 0; i < feeds; i++)
        {
            _polls.Add(new System.Threading.Timer(poll, i, Interval, Interval));
        }
    }

    public int Polls { get; private set; }

    public int Feeds => _polls.Count;

    public void Dispose() => _polls.ForEach(static timer => timer.Dispose());

    private void Poll(object? feed) => Polls++;
}

/// <summary>Runs report jobs on timers that it keeps, so it can stop them; the timers' callbacks are all that reference the jobs.</summary>
internal static class ReportScheduler
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    public static readonly List<System.Threading.Timer> Timers = [];

    public static void Schedule(ReportJob job) => Timers.Add(new System.Threading.Timer(job.Run, null, Interval, Interval));
}

/// <summary>Synchronizes folders on <see cref="System.Timers.Timer"/>s that it keeps; the timers' handlers are all that reference the folders.</summary>
internal static class SyncService
{
    public static readonly List<System.Timers.Timer> Timers = [];

    public static void Start(FolderSync sync)
    {
        var timer = new System.Timers.Timer(TimeSpan.FromMinutes(5));
        timer.Elapsed += sync.OnSync;
        timer.Start();
        Timers.Add(timer);
    }
}

/// <summary>Sends one reminder an hour from now: a timer that fires once, then lets its note go.</summary>
internal sealed class ReminderNote
{
    private readonly System.Threading.Timer _due;

    public ReminderNote(string text)
    {
        Text = text;
        _due = new System.Threading.Timer(Send, null, TimeSpan.FromHours(1), Timeout.InfiniteTimeSpan);
    }

    public string Text { get; }

    public bool Sent { get; private set; }

    private void Send(object? state) => Sent = true;
}

/// <summary>
/// Evicts stale entries from a cache every minute. Its timer holds it only weakly, so the janitor is collected once its
/// cache drops it, and the timer stops when the garbage collector finalizes it.
/// </summary>
internal sealed class CacheJanitor
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly System.Threading.Timer _sweep;

    public CacheJanitor() =>
        _sweep = new System.Threading.Timer(static state => Sweep((WeakReference<CacheJanitor>)state!), new WeakReference<CacheJanitor>(this), Interval, Interval);

    public int Sweeps { get; private set; }

    private static void Sweep(WeakReference<CacheJanitor> janitor)
    {
        if (janitor.TryGetTarget(out CacheJanitor? target))
        {
            target.Sweeps++;
        }
    }
}

/// <summary>The stock symbols and user sessions on screen.</summary>
internal static class Dashboard
{
    /// <summary>Watchers of the symbols the user pinned. They are in use, and closed when unpinned.</summary>
    public static readonly List<PriceWatcher> Pinned = [];

    /// <summary>The janitors of the caches behind the dashboard's panels.</summary>
    public static readonly List<CacheJanitor> Janitors = [];

    /// <summary>The open connections to the servers the dashboard shows.</summary>
    public static readonly List<ServerConnection> Connections = [];

    /// <summary>Follows the logs the dashboard shows.</summary>
    public static readonly LogTailer Tailer = new();

    /// <summary>
    /// Shows a symbol's price for a moment. The defect: the watcher is never disposed, so its timer keeps running and
    /// keeps it in memory.
    /// </summary>
    public static decimal Peek(string symbol) => new PriceWatcher(symbol).LastPrice;

    /// <summary>The same defect with a session monitor that is opened and dropped without being disposed.</summary>
    public static string Track(string sessionId) => new IdleSessionMonitor(sessionId).SessionId;

    /// <summary>The same defect with a health probe, whose timer calls a lambda that captured it.</summary>
    public static string Probe(string endpoint) => HealthProbe.Start(endpoint).Endpoint;

    /// <summary>The same defect with an audit flusher, whose timer nothing can stop.</summary>
    public static string Audit(string stream) => new AuditFlusher(stream).Stream;

    /// <summary>The same defect with a status badge, whose timer comes from a helper that wraps its method.</summary>
    public static string Badge(string label) => new StatusBadge(label).Label;

    /// <summary>The same defect with a session heartbeat, whose timer gets it as its state.</summary>
    public static string Beat(string session) => new SessionHeartbeat(session).Session;

    /// <summary>The same defect with a retry queue, whose timer nothing can stop.</summary>
    public static string Retry(string name) => new RetryQueue(name).Name;

    /// <summary>Starts a cleanup job and drops it; the timer registry keeps its timer, and can stop it.</summary>
    public static string Cleanup(string target) => new CleanupJob(target).Target;

    /// <summary>Starts a message relay and drops it; the message bus keeps its callback, and so the relay.</summary>
    public static string Relay(string topic) => new MessageRelay(topic).Topic;

    /// <summary>Shows how many feeds a reader polls, and drops the reader without disposing it: one object.</summary>
    public static int CountFeeds(int feeds) => new FeedReader(feeds).Feeds;

    /// <summary>Shows a symbol's price for a moment and closes its watcher, as it should be done.</summary>
    public static decimal PeekAndClose(string symbol)
    {
        using var watcher = new PriceWatcher(symbol);
        return watcher.LastPrice;
    }
}
