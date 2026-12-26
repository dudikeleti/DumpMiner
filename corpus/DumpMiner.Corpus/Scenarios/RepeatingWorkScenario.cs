// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Monitoring;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Objects that something runs again and again, on timers other than the plain periodic ones of <see cref="TimerLeakScenario"/>.</summary>
internal sealed class RepeatingWorkScenario : Scenario
{
    /// <summary>Timers of other classes, and timers that fire once and are started again.</summary>
    public static readonly RepeatingWorkScenario Timers = new(
        "timer-leak-kinds",
        "Dropped objects stay alive because of timers of TimeProvider and Rx, and of timers that are started again",
        "210 TerminalLinks connected twice, which put a second timer of TimeProvider over the first, and were closed, which " +
        "stopped only the second. 180 TrendLines subscribed to an Rx interval and dropped the subscription. 160 MailFetchers " +
        "and 130 TurnstileCounters have a timer that fires once, a System.Threading.Timer and a System.Timers.Timer, and " +
        "start it again each time. 110 PumpMonitors have three timers each and form a cycle with their log. The program " +
        "dropped all of them, nothing in use references one, and their timers call them for as long as the program runs.",
        [
            new Leak("link", typeof(TerminalLink), "TerminalLink+<>c.<Connect>", "periodic", 210, static name =>
            {
                using var link = new TerminalLink(name);
                link.Connect();
                link.Connect();
            }),
            new Leak("trend", typeof(TrendLine), "TrendLine.Draw", "periodic", 180, static name => _ = new TrendLine(name)),
            new Leak("fetcher", typeof(MailFetcher), "MailFetcher.Fetch", "started-again", 160, static name => _ = new MailFetcher(name)),
            new Leak("counter", typeof(TurnstileCounter), "TurnstileCounter.OnRead", "started-again", 130, static name => _ = new TurnstileCounter(name)),
            new Leak("pump", typeof(PumpMonitor), "PumpMonitor.Measure", "periodic", 110, static name => _ = new PumpMonitor(name)),
        ]);

    /// <summary>Async methods that wait for a timer in a loop.</summary>
    public static readonly RepeatingWorkScenario Loops = new(
        "timer-leak-loops",
        "Dropped objects stay alive because async loops on them never end",
        "170 GateScreens and 140 SensorFeeds wait for a PeriodicTimer in a loop, 150 ParcelPolls and 120 ChatPresences for " +
        "a Task.Delay. Nothing awaits the loops, nothing ends them, and nothing else references the objects, which the " +
        "program dropped.",
        [
            new Leak("board", typeof(GateScreen), "GateScreen.KeepCurrentAsync", "loop", 170, static name => new GateScreen(name).Show()),
            new Leak("feed", typeof(SensorFeed), "SensorFeed.Follow", "loop", 140, static name => SensorFeed.Follow(new SensorFeed(name))),
            new Leak("poll", typeof(ParcelPoll), "ParcelPoll.PollAsync", "delay-loop", 150, static name => new ParcelPoll(name).Start()),
            new Leak("presence", typeof(ChatPresence), "ChatPresence.<Start>", "delay-loop", 120, static name => new ChatPresence(name).Start()),
        ]);

    /// <summary>The same kinds of timers and loops, each of which something in use can end or waits for, or that end by themselves.</summary>
    public static readonly RepeatingWorkScenario InUse = new(
        "repeating-work-in-use",
        "Trap: timers and loops that something in use can end, or that run once",
        "ProbeHost, whose task a static field holds, awaits the loops of 150 EndpointProbes that nothing else references. " +
        "Backgrounds holds the tasks of the loops of 150 MailboxWatches, the TimeProvider timers of 150 CameraViews and the " +
        "Rx subscriptions of 150 LoadLines. 150 ExportPolls ask in a loop whether an export is ready, and complete the task " +
        "that a request for it awaits. 300 ReceiptMails wait an hour in a Task.Delay outside their loop, and 300 SeatLeases " +
        "have a timer that fires once, which their callback stops and only another method sets again. The program is done " +
        "with none of them, or their timers let them go, so a timer-leak finding is a false positive.",
        []);

    private const int OfEach = 150;
    private const int Once = 300;

    private readonly Leak[] _leaks;

    private RepeatingWorkScenario(string name, string title, string description, Leak[] leaks)
    {
        Name = name;
        Title = title;
        Description = description;
        _leaks = leaks;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _leaks.Length == 0 ? "none" : "timer-leak";

    public override IReadOnlyList<string> TrapFor => _leaks.Length == 0 ? ["timer-leak"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => TimerLeakScenario.Leaks(facts);

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On a thread that ends, so the stack that built them, full of their addresses, is not in the dump.
        ScenarioContext.StartThread("Monitoring", _leaks.Length == 0 ? Use : Drop).Join();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        if (_leaks.Length == 0)
        {
            return new JsonObject
            {
                ["probeType"] = typeof(EndpointProbe).FullName,
                ["probes"] = OfEach,
                ["probesAwaitedBy"] = $"{typeof(ProbeHost).FullName}.<Running>k__BackingField",
                ["watchType"] = typeof(MailboxWatch).FullName,
                ["watches"] = OfEach,
                ["watchesIn"] = $"{typeof(Backgrounds).FullName}.{nameof(Backgrounds.Loops)}",
                ["pollType"] = typeof(ExportPoll).FullName,
                ["polls"] = OfEach,
                ["viewType"] = typeof(CameraView).FullName,
                ["views"] = OfEach,
                ["viewsIn"] = $"{typeof(Backgrounds).FullName}.{nameof(Backgrounds.Timers)}",
                ["lineType"] = typeof(LoadLine).FullName,
                ["lines"] = OfEach,
                ["linesIn"] = $"{typeof(Backgrounds).FullName}.{nameof(Backgrounds.Subscriptions)}",
                ["receiptType"] = typeof(ReceiptMail).FullName,
                ["receipts"] = Once,
                ["leaseType"] = typeof(SeatLease).FullName,
                ["leases"] = Once,

                // The probes', the views' and the lines', and the one by which Rx sees that the system's clock was set.
                ["periodicTimers"] = (3 * OfEach) + 1,
            };
        }

        var facts = new JsonObject();
        foreach (Leak leak in _leaks)
        {
            facts[$"{leak.Group}Type"] = leak.Type.FullName;
            facts[$"{leak.Group}Callback"] = TimerLeakScenario.MethodName(leak.Type, leak.Method);
            facts[$"{leak.Group}Form"] = leak.Form;
            facts[$"{leak.Group}s"] = leak.Count;
        }

        return facts;
    }

    private static void Use()
    {
        ProbeHost.Start(OfEach);
        for (int i = 0; i < OfEach; i++)
        {
            new MailboxWatch($"mailbox-{i}").Start();
            _ = ExportPoll.RequestAsync($"export-{i}");
            _ = new CameraView($"camera-{i}");
            _ = new LoadLine($"machine-{i}");
        }

        for (int i = 0; i < Once; i++)
        {
            new ReceiptMail($"customer-{i}").SendLater();
            _ = new SeatLease($"player-{i}");
        }
    }

    private void Drop()
    {
        foreach (Leak leak in _leaks)
        {
            for (int i = 0; i < leak.Count; i++)
            {
                leak.Create($"{leak.Group}-{i}");
            }
        }
    }

    /// <summary>Objects of one type that the program drops while a timer still calls them.</summary>
    /// <param name="Group">What the facts call them.</param>
    /// <param name="Type">Their type.</param>
    /// <param name="Method">The method that runs on them, after its namespace; of a lambda, the start of its name.</param>
    /// <param name="Form">What makes it run again: <c>periodic</c>, <c>started-again</c>, <c>loop</c> or <c>delay-loop</c>.</param>
    /// <param name="Count">How many there are.</param>
    /// <param name="Create">Makes one, starts its work, and drops it.</param>
    private sealed record Leak(string Group, Type Type, string Method, string Form, int Count, Action<string> Create);
}
