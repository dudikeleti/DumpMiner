// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Bakeries;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Many threads outside the pool that no one stack shows: a library starts and runs them, with no method of the program on
/// their stacks, or the threads of one method wait in two places, neither with 100 of them.
/// </summary>
internal sealed class ManyThreadsScenario : Scenario
{
    private const int Panels = 130;
    private const int TillsAtRest = 60;
    private const int TillsPrinting = 55;

    private const string PanelMethod = "System.Reactive.ObserveOnObserverLongRunning<DumpMiner.Corpus.Scenarios.Bakeries.PriceChange>.Drain";
    private const string TillMethod = "DumpMiner.Corpus.Scenarios.Bakeries.Till.Serve";

    /// <summary>A thread that Rx starts for each observer.</summary>
    public static readonly ManyThreadsScenario OfALibrary = new(
        "library-threads",
        $"Each of {Panels} price panels observes on a thread that Rx starts for it",
        $"Each of {Panels} price panels subscribes with ObserveOn(TaskPoolScheduler.Default). That scheduler offers long-running " +
        "work, so Rx starts a thread for each subscription, which waits for the next price: a thread for each panel, which is " +
        "the excessive-threads problem. No method of the program is on their stacks, only Rx's and .NET's.",
        ArrangePanels);

    /// <summary>A thread for each till, and the tills wait in two places.</summary>
    public static readonly ManyThreadsScenario InTwoWaits = new(
        "till-threads",
        $"A thread for each of {TillsAtRest + TillsPrinting} tills, which wait in two places",
        $"A bakery gives each of {TillsAtRest + TillsPrinting} tills a thread that runs Till.Serve. {TillsAtRest} of them wait for the " +
        $"next article and {TillsPrinting} for the receipt printer. Neither wait has 100 threads, but the threads of one method " +
        "do: a thread for each till, which is the excessive-threads problem. They wait for signals, not for locks.",
        ArrangeTills);

    private readonly Func<JsonObject> _arrange;

    private ManyThreadsScenario(string name, string title, string description, Func<JsonObject> arrange)
    {
        Name = name;
        Title = title;
        Description = description;
        _arrange = arrange;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => "excessive-threads";

    /// <summary>
    /// The JIT may not optimize the threads' methods while they start: on a busy machine the later threads then run code in which
    /// the method that the case is about is a part of its caller, and no stack names it.
    /// </summary>
    public override IReadOnlyDictionary<string, string> ProcessEnvironment { get; } =
        new Dictionary<string, string> { ["DOTNET_TieredCompilation"] = "0" };

    public override JsonObject Arrange(ScenarioContext context) => _arrange();

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new ExpectedFinding(Problem, [Subject.Method(facts["sameMethod"]!.GetValue<string>())])];

    private static JsonObject ArrangePanels()
    {
        var prices = new PriceFeed();
        PricePanel[] panels = [.. Enumerable.Range(0, Panels).Select(i => new PricePanel(prices, article: i))];

        // Rx takes its thread when the first price comes.
        prices.Publish(new PriceChange(Article: 7, Cents: 1_250));
        ScenarioContext.WaitUntil(
            () => panels.All(static p => p.Thread is { } thread && (thread.ThreadState & ThreadState.WaitSleepJoin) != 0),
            "every panel has shown the first price and waits for the next one");
        return Facts(PanelMethod, Panels);
    }

    private static JsonObject ArrangeTills()
    {
        var bakery = new Bakery();
        bakery.Open(TillsAtRest + TillsPrinting);
        foreach (Till till in bakery.Tills.Take(TillsPrinting))
        {
            till.PrintReceipt();
        }

        ScenarioContext.WaitUntil(
            () => bakery.Tills.Count(static t => t.IsPrinting) == TillsPrinting && bakery.Tills.All(static t => (t.Thread.ThreadState & ThreadState.WaitSleepJoin) != 0),
            "every till waits");
        JsonObject facts = Facts(TillMethod, TillsAtRest + TillsPrinting);
        facts["largestStack"] = TillsAtRest;
        return facts;
    }

    private static JsonObject Facts(string method, int threads) => new()
    {
        ["sameMethod"] = method,
        ["sameMethodThreads"] = threads,
    };
}
