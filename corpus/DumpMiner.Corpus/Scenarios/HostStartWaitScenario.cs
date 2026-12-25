// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.TicketOffice;
using Microsoft.Extensions.Hosting;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Applications that wait for themselves to start; next to others that wait for something else.</summary>
internal sealed class HostStartWaitScenario : Scenario
{
    private const string Types = "DumpMiner.Corpus.Scenarios.TicketOffice.";

    private static readonly List<Task> Starting = [];

    public override string Name => "host-start-wait";

    public override string Title => "Hosted services wait in StartAsync for the application to have started";

    public override string Description =>
        "Three applications of a ticket office, each a generic host, never start: a hosted service waits in StartAsync for " +
        "ApplicationStarted, which the host signals only once every StartAsync has returned. SeatMapWarmUp awaits a " +
        "TaskCompletionSource that a callback of the token completes, PosterCache a Task.Delay without an end that the token " +
        "cancels, DoorScanner a source in a field that a method of its own completes, and PriceBoard that or a stop with " +
        "Task.WhenAny. The rest can start, so a finding that names them is a false positive: BoxOffice waits an hour for its " +
        "tills, and its callback of ApplicationStarted holds what it awaits but does not complete it; NewsTicker, a " +
        "BackgroundService of the same application, waits for its start in ExecuteAsync, which the host does not wait for; " +
        "and MobileShop waits in StartAsync for the start of the box office's application, not of its own.";

    public override bool HasAsyncMethods => true;

    public override string Problem => "async-hang";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. facts["startWaits"]!.AsArray().Select(wait => new ExpectedFinding(Problem, [Subject.Method(wait!["start"]!.GetValue<string>())])),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On a thread that ends, so no stack in the dump keeps the hosts.
        ScenarioContext.StartThread("Office", () =>
        {
            IHost boxOffice = Applications.BoxOffice(TimeSpan.FromHours(1));
            Starting.AddRange(((IHost[])[Applications.Site(), Applications.Doors(), Applications.Prices(), boxOffice, Applications.Mobile(boxOffice)]).Select(static host => host.StartAsync()));
        }).Join();

        ScenarioContext.WaitUntilPoolIsQuiet();
        if (Starting.Exists(static s => s.IsCompleted))
        {
            throw new InvalidOperationException("An application has started, or failed to.");
        }

        GC.Collect();
        return new JsonObject
        {
            // By the method that the host waits for. A wait is certain when only the token, or a stop, can end it.
            ["startWaits"] = new JsonArray(
                Wait("DoorScanner.StartAsync", "DoorScanner.StartAsync", certain: false),
                Wait("PosterCache.StartAsync", "PosterCache.StartAsync", certain: true),
                Wait("PriceBoard.StartAsync", "PriceBoard.HasStartedAsync", certain: false),
                Wait("SeatMapWarmUp.StartAsync", "ApplicationStart.WhenStartedAsync", certain: true)),
            ["canEnd"] = new JsonObject
            {
                [Types + "BoxOffice.StartAsync"] = 1,
                [Types + "NewsTicker.ExecuteAsync"] = 1,
                [Types + "MobileShop.StartAsync"] = 1,
            },
        };
    }

    private static JsonObject Wait(string start, string method, bool certain) => new() { ["start"] = Types + start, ["method"] = Types + method, ["certain"] = certain };
}
