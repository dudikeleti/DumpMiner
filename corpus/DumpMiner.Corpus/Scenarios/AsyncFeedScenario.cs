// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Feeds;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Async calls that wait for a <c>ValueTask</c> whose source nothing can complete, such as a read of a channel that
/// nothing writes to, and a trap of calls that wait for sources that something can still complete.
/// </summary>
internal sealed class AsyncFeedScenario : Scenario
{
    private const int Sessions = 25;
    private const int Tickers = 15;
    private const int Commands = 10;
    private const int Relays = 8;
    private const int Waits = 5;
    private const string Topic = "orders";

    private readonly bool _dropped;

    private AsyncFeedScenario(string name, string title, string description, bool dropped)
    {
        Name = name;
        Title = title;
        Description = description;
        _dropped = dropped;
    }

    public static AsyncFeedScenario Dropped { get; } = new(
        "async-dropped-feeds",
        "Async calls read channels and wait for acknowledgements that nothing can deliver",
        "SessionFeed.Open makes a channel for each of 25 sessions and drops its writer, because the topic has no " +
        "publisher, so SessionFeed.WaitForUpdateAsync reads a channel that nothing writes to. 15 calls of " +
        "PriceTicker.FollowAsync read such channels with await foreach over ReadAllAsync. 10 calls of DeviceLink.SendAsync " +
        "await an IValueTaskSource<bool> of their own that DeviceLink.Reset forgot. 8 calls of AlarmRelay.RelayAsync got " +
        "past such a wait, and read a channel that nothing writes to. No task stands for any of these waits: each awaits a " +
        "ValueTask whose source only the waiting call can reach. Every call is still referenced, as a server keeps the " +
        "requests it serves, and waits forever.",
        dropped: true);

    public static AsyncFeedScenario Live { get; } = new(
        "async-live-feeds",
        "Trap: async calls wait for ValueTasks whose sources something can still complete",
        "The calls of async-dropped-feeds, but the writers of the 25 sessions' channels are in the publisher's list and " +
        "those of the 15 tickers in the list of feeds, those of the 8 relays in the list of devices, and the link that sent " +
        "the 10 commands still expects their acknowledgements. 5 calls receive from sockets whose other ends are open and " +
        "silent, 5 read pipes whose writers a static list keeps, and 5 wait for the next tick of a PeriodicTimer of an " +
        "hour. No call waits forever, so an async-hang finding is a false positive.",
        dropped: false);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override bool HasAsyncMethods => true;

    public override string Problem => _dropped ? "async-hang" : "none";

    public override IReadOnlyList<string> TrapFor => _dropped ? [] : ["async-hang"];

    // One finding per method that awaits a source nothing can complete.
    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. facts.Select(static fact => fact.Key)
            .Where(static key => key.EndsWith("Method", StringComparison.Ordinal))
            .Select(key => new ExpectedFinding(Problem, [Subject.Method(facts[key]!.GetValue<string>())])),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        if (!_dropped)
        {
            SessionFeed.Publishers[Topic] = [];
        }

        // On a thread that ends, so no stack in the dump keeps the address of a waiting call or of what it waits for.
        ScenarioContext.StartThread("Requests", () =>
        {
            for (int i = 0; i < Sessions; i++)
            {
                SessionFeed.Open(Topic);
            }

            for (int i = 0; i < Tickers; i++)
            {
                PriceTicker.Open(connected: !_dropped);
            }

            for (int i = 0; i < Relays; i++)
            {
                AlarmRelay.Open(connected: !_dropped);
            }

            DeviceLink link = _dropped ? new DeviceLink() : DeviceLink.Current;
            for (int i = 0; i < Commands; i++)
            {
                DeviceLink.InFlight.Add(link.SendAsync("status"));
            }

            if (_dropped)
            {
                link.Reset();
                return;
            }

            SocketFeed.Open(Waits);
            for (int i = 0; i < Waits; i++)
            {
                PipeFeed.Open();
                TokenRefresh.InFlight.Add(TokenRefresh.RunAsync(TimeSpan.FromHours(1)));
            }
        }).Join();
        GC.Collect();

        const string Feeds = "DumpMiner.Corpus.Scenarios.Feeds.";
        return _dropped
            ? new JsonObject
            {
                ["sessionMethod"] = Feeds + "SessionFeed.WaitForUpdateAsync",
                ["sessionCalls"] = Sessions,
                ["sessionWaits"] = "value-task-source",
                ["tickerMethod"] = Feeds + "PriceTicker.FollowAsync",
                ["tickerCalls"] = Tickers,
                ["tickerWaits"] = "value-task-source",
                ["commandMethod"] = Feeds + "DeviceLink.SendAsync",
                ["commandCalls"] = Commands,
                ["commandWaits"] = "value-task-source",
                ["relayMethod"] = Feeds + "AlarmRelay.RelayAsync",
                ["relayCalls"] = Relays,
                ["relayWaits"] = "value-task-source",
            }
            : new JsonObject
            {
                // The methods whose calls wait for a source that something can still complete, and how many calls each has.
                ["canEnd"] = new JsonObject
                {
                    [Feeds + "SessionFeed.WaitForUpdateAsync"] = Sessions,
                    [Feeds + "PriceTicker.FollowAsync"] = Tickers,
                    [Feeds + "DeviceLink.SendAsync"] = Commands,
                    [Feeds + "AlarmRelay.RelayAsync"] = Relays,
                    [Feeds + "SocketFeed.ReceiveAsync"] = Waits,
                    [Feeds + "PipeFeed.ReadFrameAsync"] = Waits,
                    [Feeds + "TokenRefresh.RunAsync"] = Waits,
                },

                // The calls that the verdict tells of, since nothing is found. Those that wait for a timer go on in time, so
                // they don't count among the others.
                ["waitingCalls"] = new JsonArray(
                    AsyncLockScenario.WaitingCalls(Feeds + "SessionFeed.WaitForUpdateAsync", Sessions, "a channel"),
                    AsyncLockScenario.WaitingCalls(Feeds + "PriceTicker.FollowAsync", Tickers, "a channel"),
                    AsyncLockScenario.WaitingCalls(Feeds + "DeviceLink.SendAsync", Commands, "the source of a ValueTask")),
                ["otherWaitingMethods"] = 3,
            };
    }
}
