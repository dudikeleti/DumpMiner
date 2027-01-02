// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Shop;
using Microsoft.EntityFrameworkCore;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Entity Framework Core contexts that threads use and nothing else holds: some are done with what they track, some are not.</summary>
internal sealed class ContextsInUseScenario : Scenario
{
    /// <summary>One context for all batches of a job, and one for each thread of a service.</summary>
    public static readonly ContextsInUseScenario Reused = new(
        "efcore-reused-contexts",
        "A job and the threads of a service keep their Entity Framework Core contexts from batch to batch",
        $"SettlementJob imports {Files} files of {SettlementJob.OrdersPerFile} orders with 3 lines each on a thread of its own, saves each file, and waits " +
        "for the next. It uses one ShopContext for all of them, SettlementJob._db, so the context still tracks every order that " +
        $"it saved. {Printers} threads that print pick lists each keep a PickingContext in the ThreadLocal PickLists.Session, which " +
        $"tracks the {Lists} lists of {OrdersPerList} orders that the thread has printed. No singleton and no root scope holds any of the " +
        "contexts, and nearly all that they track is as the database has it.",
        isTrap: false);

    /// <summary>Contexts that work with what they track.</summary>
    public static readonly ContextsInUseScenario AtWork = new(
        "efcore-units-of-work",
        "Trap: the Entity Framework Core contexts of a large change and of many requests track what they work with",
        $"OrdersInWork.Reprice has given a discount on {Repriced} orders and is saving them: its context tracks them with " +
        $"their lines, and a quarter of the entities are changed. {Requests} requests each show {Shown} orders and wait for an answer, " +
        "each with a context of its own that tracks what it shows and ends with it. Neither memory growth nor a leak is a " +
        "correct finding.",
        isTrap: true);

    private const int Files = 24;
    private const int Printers = 5;
    private const int Lists = 25;
    private const int OrdersPerList = 100;
    private const int Repriced = 10_000;
    private const int Requests = 12;
    private const int Shown = 1_200;

    private readonly bool _isTrap;

    private ContextsInUseScenario(string name, string title, string description, bool isTrap)
    {
        Name = name;
        Title = title;
        Description = description;
        _isTrap = isTrap;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _isTrap ? "none" : "memory-growth";

    public override IReadOnlyList<string> TrapFor => _isTrap ? ["memory-growth", "memory-leak"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => _isTrap
        ? []
        :
        [
            new(Problem, [Subject.Field(facts["jobContextIn"]!.GetValue<string>()), Subject.Type(typeof(ShopContext).FullName!)]),
            new(Problem, [Subject.Type(typeof(PickingContext).FullName!)]),
        ];

    // The ThreadLocal reaches the contexts of all threads, so it holds much of the heap.
    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => _isTrap ? [] : [new("large-retention", [])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        JsonObject facts = _isTrap ? ArrangeAtWork() : ArrangeReused();
        GC.Collect();
        return facts;
    }

    private static JsonObject ArrangeReused()
    {
        var imported = ShopDatabase.Create("settlements", orders: 0);
        var job = new SettlementJob(new ShopContext(Options(imported)), Files);
        SettlementJob.Current = job;
        ScenarioContext.StartThread("Settlement import", job.Run);

        PickLists.Options = Options(ShopDatabase.Create("shop", Printers * Lists * OrdersPerList));
        for (int i = 0; i < Printers; i++)
        {
            int first = i * Lists * OrdersPerList;
            ScenarioContext.StartThread($"Pick lists {i + 1}", () => PickLists.Run(first, Lists, OrdersPerList));
        }

        ScenarioContext.WaitUntil(() => job.Waits && PickLists.Printed == Printers, "the job and the threads wait for more work");
        return new JsonObject
        {
            ["contextTypes"] = new JsonArray(typeof(ShopContext).FullName, typeof(PickingContext).FullName),
            ["contexts"] = new JsonArray(1, Printers),
            ["entitiesOfEach"] = new JsonArray(Files * SettlementJob.OrdersPerFile * (1 + ShopDatabase.LinesPerOrder), Lists * OrdersPerList * (1 + ShopDatabase.LinesPerOrder)),
            ["usedByThreads"] = true,
            ["jobContextIn"] = $"{typeof(SettlementJob).FullName}._db",
        };
    }

    private static JsonObject ArrangeAtWork()
    {
        DbContextOptions<ShopContext> options = Options(ShopDatabase.Create("shop", Math.Max(Repriced, Requests * Shown)));
        for (int i = 0; i < Requests; i++)
        {
            int first = i * Shown;
            ScenarioContext.StartThread($"Request {i + 1}", () => OrdersInWork.Show(options, first, Shown));
        }

        var save = new ManualResetEventSlim();
        ScenarioContext.StartThread("Reprice", () => OrdersInWork.Reprice(options, Repriced, save));
        ScenarioContext.WaitUntil(() => OrdersInWork.Shown == Requests && OrdersInWork.Repriced, "the requests have loaded their orders and the change saves its own");
        return new JsonObject
        {
            ["contextTypes"] = new JsonArray(typeof(ShopContext).FullName),
            ["contexts"] = new JsonArray(1 + Requests),
            ["entitiesOfRequest"] = Shown * (1 + ShopDatabase.LinesPerOrder),
            ["entitiesOfChange"] = Repriced * (1 + ShopDatabase.LinesPerOrder),
        };
    }

    private static DbContextOptions<ShopContext> Options(ShopDatabase database) =>
        new DbContextOptionsBuilder<ShopContext>().UseSqlite(database.ConnectionString).Options;
}
