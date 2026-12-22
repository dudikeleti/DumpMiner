// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Integrations;
using DumpMiner.Corpus.Scenarios.Storefront;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Requests to an ASP.NET Core app on Kestrel wait for an inventory service that does not answer.</summary>
internal sealed class WebRequestsScenario : Scenario
{
    private const int Requests = 48;

    // Each blocked request holds a pool thread, and the pool adds threads one at a time once it has as many as processors.
    private const int MinimumBlocked = 12;

    private const string BlockingMethod = "DumpMiner.Corpus.Scenarios.Storefront.OrdersController.GetAvailability";

    // How long the trap's thread pool must finish no work item before the dump.
    private static readonly TimeSpan QuietPool = TimeSpan.FromMilliseconds(500);

    private readonly bool _blocks;

    private WebRequestsScenario(string name, string title, string description, bool blocks)
    {
        Name = name;
        Title = title;
        Description = description;
        _blocks = blocks;
    }

    public static WebRequestsScenario SyncOverAsync { get; } = new(
        "aspnetcore-sync-over-async",
        "ASP.NET Core requests block thread-pool threads on an inventory call (sync over async)",
        "The storefront, an ASP.NET Core app with controllers on Kestrel, gets 48 requests for " +
        "/api/orders/{id}/availability. OrdersController.GetAvailability calls the inventory service through a typed " +
        "HttpClient and blocks on the call's Task.Result, and the service never answers. Each request holds a thread-pool " +
        "thread, the pool adds threads slowly, and the requests that have no thread yet wait in its queue.",
        blocks: true);

    public static WebRequestsScenario SlowDependency { get; } = new(
        "aspnetcore-slow-dependency",
        "ASP.NET Core requests await an inventory service that does not answer (trap)",
        "The storefront of aspnetcore-sync-over-async gets the same 48 requests on /api/v2/orders/{id}/availability, " +
        "whose action awaits the inventory service instead of blocking on it. The service never answers, so every " +
        "request is in flight, but no thread waits: each request is an async call that waits for a socket, which the " +
        "service can still answer or the client's timeout end. Neither sync over async, nor a starved thread pool, " +
        "nor an async call that waits forever is a correct finding.",
        blocks: false);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override bool HasAsyncMethods => true;

    public override string Problem => _blocks ? "sync-over-async" : "none";

    public override IReadOnlyList<string> TrapFor => _blocks ? [] : ["sync-over-async", "thread-pool-starvation", "async-hang"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        _blocks ? [new(Problem, [Subject.Method(facts["blockingMethod"]!.GetValue<string>())])] : [];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        _blocks ? [new("thread-pool-starvation", [])] : [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var inventory = LoopbackHttpServer.Start();
        StorefrontApp storefront = StorefrontApp.Start(inventory);
        string route = _blocks ? "api/orders/{0}/availability" : "api/v2/orders/{0}/availability";
        Shoppers.Send(storefront.Address, Requests, i => string.Format(CultureInfo.InvariantCulture, route, 1000 + i));

        // A blocked pool thread may not have sent its call yet: sending needs a pool thread too.
        if (_blocks)
        {
            ScenarioContext.WaitUntil(() => StorefrontMetrics.InventoryCalls >= MinimumBlocked, $"{MinimumBlocked} requests block on the inventory service");
        }
        else
        {
            ScenarioContext.WaitUntil(() => inventory.Held == Requests, $"{Requests} requests wait for the inventory service");

            // The last request reaches the service before the pool threads that sent and served it are back in the
            // pool, and the trap says that none runs or blocks: the dump waits until the pool has finished no work
            // item for a while.
            long completed = -1;
            DateTime quietSince = DateTime.UtcNow;
            ScenarioContext.WaitUntil(
                () =>
                {
                    long now = ThreadPool.CompletedWorkItemCount;
                    if (now != completed || ThreadPool.PendingWorkItemCount > 0)
                    {
                        completed = now;
                        quietSince = DateTime.UtcNow;
                        return false;
                    }

                    return DateTime.UtcNow - quietSince >= QuietPool;
                },
                "the thread pool has finished no work item for a while");
        }

        var facts = new JsonObject
        {
            ["server"] = storefront.Address.ToString(),
            ["route"] = "/" + string.Format(CultureInfo.InvariantCulture, route, "{id}"),
            ["requests"] = Requests,
            ["inventoryCalls"] = StorefrontMetrics.InventoryCalls,
            ["callsTheServiceGot"] = inventory.Held,
            ["inventoryOrigin"] = inventory.Origin,
            ["controllerType"] = typeof(OrdersController).FullName,
        };
        if (_blocks)
        {
            facts["blockingMethod"] = BlockingMethod;
            facts["minimumBlockedThreads"] = StorefrontMetrics.InventoryCalls;
        }

        return facts;
    }
}
