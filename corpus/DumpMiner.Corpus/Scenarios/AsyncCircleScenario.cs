// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Assortment;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Async calls that await each other in a circle, or their own task, so none can complete although static fields hold them
/// all; next to calls that await each other with a limit, and calls that share what they wait for.
/// </summary>
internal sealed class AsyncCircleScenario : Scenario
{
    private const string Types = "DumpMiner.Corpus.Scenarios.Assortment.";

    private static readonly List<Task> InFlight = [];

    private static readonly string[] Asked = ["outlet", "outlet", "outlet", "winter", "gifts", "gifts", "kids"];

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    public override string Name => "async-circles";

    public override string Title => "Async calls wait forever because they await each other in a circle";

    public override string Description =>
        "Four categories of CategoryTree derive from each other in pairs, so 4 calls of CategoryTree.LoadAsync await each " +
        "other in 2 circles, and 7 calls of CategoryTree.DescribeAsync wait for them; the loads are cached in a static " +
        "tree. The loop of StockFeed.ReadAsync awaits StockFeed.StopAsync, which awaits the loop. 3 calls of " +
        "ProductImages.DrawAsync await a list of tasks, each its own among them, with Task.WhenAll. Bundle.PriceAsync awaits " +
        "its parts with Task.WhenAll, and one part, Bundle.PriceOfPartAsync, awaits the bundle; Bundle.LabelAsync awaits a " +
        "TaskCompletionSource that only the call of Bundle.PriceAsync holds. The rest can end, so a finding that names them " +
        "is a false positive: 2 calls of Handover that await each other for two hours at most, with WaitAsync and " +
        "Task.WhenAny, and a DeliveryRound whose 6 calls of DeliverAsync wait for one delay of an hour, and whose report " +
        "waits for them all.";

    public override bool HasAsyncMethods => true;

    public override string Problem => "async-hang";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. facts["circles"]!.AsArray().Select(circle => new ExpectedFinding(
            Problem, [.. circle!["methods"]!.AsArray().Select(static m => Subject.Method(m!.GetValue<string>()))])),
        new ExpectedFinding(Problem, [Subject.Method(facts["heldByACircleMethod"]!.GetValue<string>())]),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On a thread that ends, so no stack in the dump keeps the address of a waiting call or of what it waits for.
        ScenarioContext.StartThread("Shop", static () =>
        {
            CategoryTree.Current = new CategoryTree(new Dictionary<string, string?>
            {
                ["all"] = null,
                ["shoes"] = "all",
                ["outlet"] = "winter",
                ["winter"] = "outlet",
                ["gifts"] = "kids",
                ["kids"] = "gifts",
            });
            InFlight.AddRange(Asked.Select(CategoryTree.Current.DescribeAsync));

            // The same code ends where there is no circle: a category that derives from another, and the traps when their
            // hour is over.
            var soon = TimeSpan.FromMilliseconds(50);
            Handover.Log.Enqueue($"{Handover.Watch.Elapsed.TotalMilliseconds:F1} arranged");
            Task[] withoutCircles = [CategoryTree.Current.DescribeAsync("shoes"), .. new Handover(soon).Start(), DeliveryRound.ReportAsync(6, soon)];
            bool all = Task.WaitAll(withoutCircles, TimeSpan.FromMinutes(1));
            Handover.Log.Enqueue($"{Handover.Watch.Elapsed.TotalMilliseconds:F1} {(all ? "all-over" : "HUNG " + string.Join(",", withoutCircles.Select(static t => t.Status)))}");
            if (Environment.GetEnvironmentVariable("PROBE_LOG") is { } log)
            {
                System.IO.File.AppendAllText(log, string.Join(" | ", Handover.Log) + Environment.NewLine);
            }

            InFlight.Add(new StockFeed().Start());
            InFlight.AddRange(Enumerable.Range(0, 3).Select(static _ => new ProductImages().Draw()));
            InFlight.Add(new Bundle().Price(4, out Task<string> label));
            InFlight.Add(label);
            InFlight.AddRange(new Handover(Hour).Start());
            InFlight.Add(DeliveryRound.ReportAsync(6, Hour));
        }).Join();

        // The calls resume on the thread pool, each until it reaches the await it stays at.
        ScenarioContext.WaitUntil(static () => ThreadPool.PendingWorkItemCount == 0, "every call on the thread pool waits");
        Thread.Sleep(500);
        if (InFlight.Exists(static t => t.IsCompleted))
        {
            throw new InvalidOperationException("A call that must wait has completed.");
        }

        GC.Collect();
        return new JsonObject
        {
            ["circles"] = new JsonArray(
                Circle(calls: 4, circles: 2, waiting: 7, "CategoryTree.LoadAsync"),
                Circle(calls: 3, circles: 3, waiting: 0, "ProductImages.DrawAsync"),
                Circle(calls: 2, circles: 1, waiting: 0, "Bundle.PriceAsync", "Bundle.PriceOfPartAsync"),
                Circle(calls: 2, circles: 1, waiting: 0, "StockFeed.ReadAsync", "StockFeed.StopAsync")),
            ["waitingMethod"] = Types + "CategoryTree.DescribeAsync",
            ["heldByACircleMethod"] = Types + "Bundle.LabelAsync",
            ["canEnd"] = new JsonObject
            {
                [Types + "Handover.GiveAsync"] = 1,
                [Types + "Handover.TakeAsync"] = 1,
                [Types + "DeliveryRound.ReportAsync"] = 1,
                [Types + "DeliveryRound.LoadVanAsync"] = 1,
                [Types + "DeliveryRound.DeliverAsync"] = 6,
            },
            ["inFlight"] = new JsonObject { [$"{GetType().FullName}.{nameof(InFlight)}"] = InFlight.Count },
        };
    }

    private static JsonObject Circle(int calls, int circles, int waiting, params string[] methods) => new()
    {
        ["methods"] = new JsonArray([.. methods.Select(static m => (JsonNode)(Types + m))]),
        ["calls"] = calls,
        ["circles"] = circles,
        ["waiting"] = waiting,
    };
}
