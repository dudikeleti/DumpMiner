// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Shop;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>An Entity Framework Core context that tracks many entities, kept by a singleton or by a unit of work in progress.</summary>
internal sealed class DbContextScenario : Scenario
{
    private const int Orders = 25_000;

    private const string RootScope = "Microsoft.Extensions.DependencyInjection.ServiceLookup.ServiceProviderEngineScope";

    private readonly bool _captive;

    private DbContextScenario(string name, string title, string description, bool captive)
    {
        Name = name;
        Title = title;
        Description = description;
        _captive = captive;
    }

    public static DbContextScenario Captive { get; } = new(
        "efcore-captive-context",
        "A singleton worker keeps its Entity Framework Core context, which tracks every order it exported",
        "The shop's worker service registers ShopContext with AddDbContext, a new context for each scope, and the " +
        "hosted service OrderExportWorker takes one in its constructor. A hosted service is a singleton, and outside " +
        "Development the host does not validate scopes, so the worker keeps the context that the root scope made for it " +
        "in OrderExportWorker._db for as long as the process runs. Each batch loads 2,000 placed orders with their lines, " +
        "marks them exported and saves them; the context's change tracker keeps all of them, so after 25,000 orders it " +
        "tracks 100,000 entities with their original values, and grows with every order the shop takes.",
        captive: true);

    public static DbContextScenario ImportInProgress { get; } = new(
        "efcore-import-in-progress",
        "An import's Entity Framework Core context tracks 25,000 new orders while it waits for the database (trap)",
        "The shop's nightly import of a marketplace's orders makes a scope and a ShopContext of its own, adds 25,000 " +
        "orders with 3 lines each, and begins a transaction to save them, which waits for the database's write lock that " +
        "a report holds. The context's change tracker holds 100,000 entities and keeps them alive on its own, but only " +
        "the import's scope and thread hold the context, and the scope disposes it when the import ends: neither memory " +
        "growth nor a leak is a correct finding.",
        captive: false);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override bool HasAsyncMethods => _captive;

    public override string Problem => _captive ? "memory-growth" : "none";

    public override IReadOnlyList<string> TrapFor => _captive ? [] : ["memory-growth", "memory-leak"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        _captive ? [new(Problem, [Subject.Field(facts["heldBy"]!.GetValue<string>()), Subject.Type(facts["contextType"]!.GetValue<string>())])] : [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var facts = new JsonObject
        {
            ["contextType"] = typeof(ShopContext).FullName,
            ["entityTypes"] = new JsonArray(typeof(Order).FullName, typeof(OrderLine).FullName),
            ["orders"] = Orders,
            ["trackedEntities"] = Orders * (1 + ShopDatabase.LinesPerOrder),
        };

        if (_captive)
        {
            var database = ShopDatabase.Create("shop", Orders);
            IHost host = database.StartHost(services => services.AddHostedService<OrderExportWorker>());
            OrderExportWorker worker = host.Services.GetServices<IHostedService>().OfType<OrderExportWorker>().Single();
            ScenarioContext.WaitUntil(() => worker.Idle, "the worker has exported every order");
            facts["heldBy"] = "DumpMiner.Corpus.Scenarios.Shop.OrderExportWorker._db";

            // The root scope that made the context keeps it to dispose it with the app, so the field is not its only holder.
            facts["alsoHeldBy"] = RootScope;
            facts["exported"] = worker.Exported;
        }
        else
        {
            var database = ShopDatabase.Create("marketplace", orders: 0);
            IHost host = database.StartHost(_ => { });
            database.HoldWriteLock();
            Thread import = ScenarioContext.StartThread("Marketplace import", () => MarketplaceImport.Run(host.Services, Orders));
            ScenarioContext.WaitUntil(
                () => MarketplaceImport.Saving && (import.ThreadState & ThreadState.WaitSleepJoin) != 0,
                "the import waits for the database's write lock");
            facts["thread"] = new JsonObject
            {
                ["name"] = import.Name,
                ["managedThreadId"] = import.ManagedThreadId,
                ["method"] = "DumpMiner.Corpus.Scenarios.Shop.MarketplaceImport.Run",
            };
        }

        GC.Collect();
        return facts;
    }
}
