// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Monitoring;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Objects that start a periodic timer and are dropped without disposing it, and a trap of timers in use.</summary>
internal sealed class TimerLeakScenario : Scenario
{
    private const int Watchers = 300;
    private const int Monitors = 150;
    private const int Flushers = 120;
    private const int Probes = 200;
    private const int Badges = 110;
    private const int Heartbeats = 120;
    private const int Retries = 130;
    private const int Reminders = 300;
    private const int Janitors = 150;
    private const int Connections = 200;
    private const int Jobs = 150;
    private const int Syncs = 120;
    private const int Feeds = 150;
    private const int Cleanups = 150;
    private const int Relays = 150;
    private const int Follows = 150;

    private readonly Kind _kind;

    private TimerLeakScenario(string name, string title, string description, Kind kind)
    {
        Name = name;
        Title = title;
        Description = description;
        _kind = kind;
    }

    private enum Kind
    {
        Leaked,
        LeakedThroughCallbacks,
        InUse,
    }

    public static TimerLeakScenario Leaked { get; } = new(
        "timer-leak",
        "Dropped objects stay alive because their timers keep running",
        "Dashboard.Peek creates a PriceWatcher, which starts a System.Threading.Timer that calls PriceWatcher.Refresh " +
        "every minute, and drops it without disposing it; Dashboard.Track does the same with an IdleSessionMonitor and " +
        "its System.Timers.Timer, whose Elapsed event calls IdleSessionMonitor.OnIdleCheck every 30 seconds; and " +
        "Dashboard.Audit creates an AuditFlusher that starts a System.Timers.Timer it does not even keep. The runtime's " +
        "timer queue references every active timer, so 300 watchers, 150 monitors and 120 flushers outlive a full " +
        "garbage collection although nothing else references them, and their callbacks keep running.",
        Kind.Leaked);

    public static TimerLeakScenario LeakedThroughCallbacks { get; } = new(
        "timer-leak-callbacks",
        "Dropped objects stay alive because timers call them through lambdas, helpers and state",
        "The same defect, with the objects reached in other ways than a method of theirs as the timer's callback. " +
        "Dashboard.Probe starts a HealthProbe whose timer calls a lambda that captured the probe; Dashboard.Badge " +
        "creates a StatusBadge whose timer comes from Ticker.Every, which wraps StatusBadge.Blink in a lambda; " +
        "Dashboard.Beat creates a SessionHeartbeat whose timer calls a static method with the heartbeat as its state; " +
        "and Dashboard.Retry creates a RetryQueue that starts a System.Timers.Timer it does not keep, whose handler is a " +
        "lambda that captured the queue and a label. 200 probes, 110 badges, 120 heartbeats and 130 retry queues " +
        "outlive a full garbage collection although nothing else references them.",
        Kind.LeakedThroughCallbacks);

    public static TimerLeakScenario InUse { get; } = new(
        "timers-in-use",
        "Trap: many timers, each with an owner that is in use, that can still stop it, or that it lets go",
        "300 PriceWatchers with periodic timers are pinned in Dashboard.Pinned, so the timers' owners are in use. " +
        "300 ReminderNotes start a timer that fires once in an hour: it keeps its note alive until then, and lets it " +
        "go after. 300 more PriceWatchers are disposed after use, which stops their timers. 150 CacheJanitors in " +
        "Dashboard.Janitors pass their timers a weak reference to themselves, which only the timer references. 200 " +
        "ServerConnections in Dashboard.Connections ping from a lambda that captured the connection. ReportScheduler " +
        "keeps the timers of 150 ReportJobs, and SyncService the System.Timers.Timers of 120 FolderSyncs, so each job " +
        "and folder is referenced only by its timer's callback, but the scheduler can still stop it. One FeedReader " +
        "that the program dropped polls 150 feeds on 150 timers that call one method: one object, not 150. 150 " +
        "dropped CleanupJobs keep their timers, which TimerRegistry also keeps and can stop, and 150 dropped " +
        "MessageRelays publish their timers' callbacks on MessageBus, which keeps them alive. Dashboard.Tailer, which " +
        "is in use, follows 150 log files on System.Timers.Timers it does not keep, whose handlers capture the tailer " +
        "and the path: the paths are captured variables, not objects that started the timers. No timer keeps alive " +
        "100 objects with one callback that the program dropped for good, so a timer-leak finding is a false positive.",
        Kind.InUse);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _kind == Kind.InUse ? "none" : "timer-leak";

    public override IReadOnlyList<string> TrapFor => Problem == "none" ? ["timer-leak"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => Leaks(facts);

    /// <summary>One finding per group of objects, named by the method their timers call and by their type.</summary>
    public static IReadOnlyList<ExpectedFinding> Leaks(JsonObject facts) =>
    [
        .. facts.Select(static fact => fact.Key)
            .Where(static key => key.EndsWith("Callback", StringComparison.Ordinal))
            .Select(key => key[..^"Callback".Length])
            .Select(group => new ExpectedFinding("timer-leak", [Subject.Method(facts[$"{group}Callback"]!.GetValue<string>()), Subject.Type(facts[$"{group}Type"]!.GetValue<string>())])),
    ];

    public override JsonObject Arrange(ScenarioContext context) => _kind switch
    {
        Kind.Leaked => ArrangeLeaked(),
        Kind.LeakedThroughCallbacks => ArrangeLeakedThroughCallbacks(),
        _ => ArrangeInUse(),
    };

    private static JsonObject ArrangeLeaked()
    {
        for (int i = 0; i < Watchers; i++)
        {
            _ = Dashboard.Peek(Symbol(i));
        }

        for (int i = 0; i < Monitors; i++)
        {
            _ = Dashboard.Track(string.Create(CultureInfo.InvariantCulture, $"session-{i}"));
        }

        for (int i = 0; i < Flushers; i++)
        {
            _ = Dashboard.Audit(string.Create(CultureInfo.InvariantCulture, $"audit-{i}"));
        }

        // Only their timers keep them alive now.
        CollectEverything();

        return new JsonObject
        {
            ["watcherType"] = typeof(PriceWatcher).FullName,
            ["watcherCallback"] = "DumpMiner.Corpus.Scenarios.Monitoring.PriceWatcher.Refresh",
            ["watchers"] = Watchers,
            ["monitorType"] = typeof(IdleSessionMonitor).FullName,
            ["monitorCallback"] = "DumpMiner.Corpus.Scenarios.Monitoring.IdleSessionMonitor.OnIdleCheck",
            ["monitors"] = Monitors,
            ["flusherType"] = typeof(AuditFlusher).FullName,
            ["flusherCallback"] = "DumpMiner.Corpus.Scenarios.Monitoring.AuditFlusher.OnFlush",
            ["flushers"] = Flushers,
        };
    }

    private static JsonObject ArrangeLeakedThroughCallbacks()
    {
        for (int i = 0; i < Probes; i++)
        {
            _ = Dashboard.Probe(string.Create(CultureInfo.InvariantCulture, $"https://service-{i}.example/health"));
        }

        for (int i = 0; i < Badges; i++)
        {
            _ = Dashboard.Badge(string.Create(CultureInfo.InvariantCulture, $"node-{i}"));
        }

        for (int i = 0; i < Heartbeats; i++)
        {
            _ = Dashboard.Beat(string.Create(CultureInfo.InvariantCulture, $"session-{i}"));
        }

        for (int i = 0; i < Retries; i++)
        {
            _ = Dashboard.Retry(string.Create(CultureInfo.InvariantCulture, $"deliveries-{i}"));
        }

        CollectEverything();

        return new JsonObject
        {
            ["probeType"] = typeof(HealthProbe).FullName,
            ["probeCallback"] = LambdaName(typeof(HealthProbe), nameof(HealthProbe.Start)),
            ["probes"] = Probes,
            ["badgeType"] = typeof(StatusBadge).FullName,
            ["badgeCallback"] = "DumpMiner.Corpus.Scenarios.Monitoring.StatusBadge.Blink",
            ["badges"] = Badges,
            ["heartbeatType"] = typeof(SessionHeartbeat).FullName,
            ["heartbeatCallback"] = "DumpMiner.Corpus.Scenarios.Monitoring.SessionHeartbeat.Beat",
            ["heartbeats"] = Heartbeats,
            ["retryQueueType"] = typeof(RetryQueue).FullName,
            ["retryQueueCallback"] = LambdaName(typeof(RetryQueue), ".ctor"),
            ["retryQueues"] = Retries,
        };
    }

    private static JsonObject ArrangeInUse()
    {
        for (int i = 0; i < Watchers; i++)
        {
            Dashboard.Pinned.Add(new PriceWatcher(Symbol(i)));
            _ = Dashboard.PeekAndClose(Symbol(Watchers + i));
        }

        for (int i = 0; i < Reminders; i++)
        {
            _ = new ReminderNote(string.Create(CultureInfo.InvariantCulture, $"Call back customer {i}"));
        }

        for (int i = 0; i < Janitors; i++)
        {
            Dashboard.Janitors.Add(new CacheJanitor());
        }

        for (int i = 0; i < Connections; i++)
        {
            Dashboard.Connections.Add(ServerConnection.Open(string.Create(CultureInfo.InvariantCulture, $"server-{i}")));
        }

        for (int i = 0; i < Jobs; i++)
        {
            ReportScheduler.Schedule(new ReportJob(string.Create(CultureInfo.InvariantCulture, $"report-{i}")));
        }

        for (int i = 0; i < Syncs; i++)
        {
            SyncService.Start(new FolderSync(string.Create(CultureInfo.InvariantCulture, $"folder-{i}")));
        }

        _ = Dashboard.CountFeeds(Feeds);

        for (int i = 0; i < Cleanups; i++)
        {
            _ = Dashboard.Cleanup(string.Create(CultureInfo.InvariantCulture, $"/var/tmp/cache-{i}"));
        }

        for (int i = 0; i < Relays; i++)
        {
            _ = Dashboard.Relay(string.Create(CultureInfo.InvariantCulture, $"orders-{i}"));
        }

        for (int i = 0; i < Follows; i++)
        {
            Dashboard.Tailer.Follow(string.Create(CultureInfo.InvariantCulture, $"/var/log/app/worker-{i}.log"));
        }

        CollectEverything();

        return new JsonObject
        {
            ["watcherType"] = typeof(PriceWatcher).FullName,
            ["pinnedIn"] = "DumpMiner.Corpus.Scenarios.Monitoring.Dashboard.Pinned",
            ["pinned"] = Watchers,
            ["reminderType"] = typeof(ReminderNote).FullName,
            ["reminders"] = Reminders,
            ["janitorsIn"] = "DumpMiner.Corpus.Scenarios.Monitoring.Dashboard.Janitors",
            ["janitors"] = Janitors,
            ["connectionsIn"] = "DumpMiner.Corpus.Scenarios.Monitoring.Dashboard.Connections",
            ["connections"] = Connections,
            ["jobTimersIn"] = "DumpMiner.Corpus.Scenarios.Monitoring.ReportScheduler.Timers",
            ["jobType"] = typeof(ReportJob).FullName,
            ["jobs"] = Jobs,
            ["syncTimersIn"] = "DumpMiner.Corpus.Scenarios.Monitoring.SyncService.Timers",
            ["syncType"] = typeof(FolderSync).FullName,
            ["syncs"] = Syncs,
            ["feedReaderType"] = typeof(FeedReader).FullName,
            ["feeds"] = Feeds,
            ["cleanupType"] = typeof(CleanupJob).FullName,
            ["cleanupTimersIn"] = "DumpMiner.Corpus.Scenarios.Monitoring.TimerRegistry.Timers",
            ["cleanups"] = Cleanups,
            ["relayType"] = typeof(MessageRelay).FullName,
            ["relayCallbacksIn"] = "DumpMiner.Corpus.Scenarios.Monitoring.MessageBus.Callbacks",
            ["relays"] = Relays,
            ["tailerIn"] = "DumpMiner.Corpus.Scenarios.Monitoring.Dashboard.Tailer",
            ["follows"] = Follows,
            ["periodicTimers"] = Watchers + Janitors + Connections + Jobs + Syncs + Feeds + Cleanups + Relays + Follows,
        };
    }

    /// <summary>
    /// The full name of a method of a type, as a method subject gives it. Of a lambda that captures nothing but
    /// <c>this</c>, or nothing at all, <paramref name="name"/> is the start of its name, which the compiler completes.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="name">The method's name, after the type's without its namespace.</param>
    public static string MethodName(Type type, string name)
    {
        string full = $"{type.Namespace}.{name}";
        if (!name.Contains('<', StringComparison.Ordinal) || full.Split(".<")[^1] is not { } lambda)
        {
            return full;
        }

        Type declaring = full.Contains("+<>c", StringComparison.Ordinal) ? type.GetNestedType("<>c", BindingFlags.NonPublic)! : type;
        return $"{declaring.FullName}.{declaring.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Single(m => m.Name.StartsWith($"<{lambda}", StringComparison.Ordinal)).Name}";
    }

    /// <summary>The name a method subject gives the lambda that a method of <paramref name="type"/> creates.</summary>
    private static string LambdaName(Type type, string creator)
    {
        MethodInfo lambda = type.GetNestedTypes(BindingFlags.NonPublic)
            .SelectMany(static nested => nested.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith($"<{creator}>", StringComparison.Ordinal));
        return $"{lambda.DeclaringType!.FullName}.{lambda.Name}";
    }

    private static string Symbol(int i) => string.Create(CultureInfo.InvariantCulture, $"SYM{i:D4}");

    private static void CollectEverything()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
