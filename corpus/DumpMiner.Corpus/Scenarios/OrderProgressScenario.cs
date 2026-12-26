// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Integrations;
using DumpMiner.Corpus.Scenarios.Storefront;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Requests to an ASP.NET Core app that never end by themselves, whose clients have left, and a trap whose clients are there.</summary>
internal sealed class OrderProgressScenario : Scenario
{
    private const int Requests = 60;
    private const string Method = "DumpMiner.Corpus.Scenarios.Storefront.OrdersController.FollowProgressAsync";

    public static readonly OrderProgressScenario Left = new(
        "aspnetcore-abandoned-requests",
        "ASP.NET Core requests go on after their clients have left",
        "60 customers follow their orders on /api/orders/{id}/progress and leave. OrdersController.FollowProgressAsync writes " +
        "to each twice a second, with a Task.Delay in between, and does not look at RequestAborted: Kestrel knows that the " +
        "connections are closed, and the 60 loops go on for ever.",
        left: true);

    public static readonly OrderProgressScenario Followed = new(
        "aspnetcore-followed-requests",
        "ASP.NET Core requests that never end and whose clients are there (trap)",
        "60 customers follow their orders as in aspnetcore-abandoned-requests and are still there. 60 more left " +
        "/api/v2/orders/{id}/progress, whose loop ends when the request is aborted. A timer-leak finding is a false positive.",
        left: false);

    private readonly bool _left;

    private OrderProgressScenario(string name, string title, string description, bool left)
    {
        Name = name;
        Title = title;
        Description = description;
        _left = left;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override bool HasAsyncMethods => true;

    public override string Problem => _left ? "timer-leak" : "none";

    public override IReadOnlyList<string> TrapFor => _left ? [] : ["timer-leak"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => _left ? [new(Problem, [Subject.Method(Method)])] : [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        int closed = 0;
        StorefrontApp storefront = StorefrontApp.Start(LoopbackHttpServer.Start(), connectionClosed: () => Interlocked.Increment(ref closed));
        Shoppers.Follow(storefront.Address, Requests, static i => string.Create(CultureInfo.InvariantCulture, $"api/orders/{1000 + i}/progress"), leave: _left);
        if (!_left)
        {
            Shoppers.Follow(storefront.Address, Requests, static i => string.Create(CultureInfo.InvariantCulture, $"api/v2/orders/{1000 + i}/progress"), leave: true);
        }

        ScenarioContext.WaitUntil(() => Volatile.Read(ref closed) == Requests, "the web server knows that the clients have left");

        // The loops that look at that end.
        Thread.Sleep(TimeSpan.FromSeconds(1));
        return new JsonObject
        {
            ["method"] = Method,
            ["requests"] = Requests,
            ["clientsLeft"] = _left ? Requests : 0,

            // None waits for code of the program: the requests wait for a timer, and the server for its next client.
            ["waitingCalls"] = new JsonArray(),
        };
    }
}
