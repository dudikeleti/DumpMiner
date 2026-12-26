// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Packing;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Threads that the program started itself block on tasks: until the async form of a method completes, or because waiting is their job.</summary>
internal sealed class OwnThreadsOnTasksScenario(string name, string title, string description, string problem, Func<JsonObject> arrange) : Scenario
{
    private const int Stations = 5;
    private const int Clerks = 3;
    private const int Lorries = 2;
    private const int Belts = 4;
    private const int Tables = 2;
    private const int Lanes = 3;
    private const int MinimumPoolThreads = 16;

    private const string Namespace = "DumpMiner.Corpus.Scenarios.Packing.";

    private readonly Func<JsonObject> _arrange = arrange;

    public static OwnThreadsOnTasksScenario AsyncCalls { get; } = new(
        "own-threads-on-async",
        "Eight threads of the program's own and two of the pool, blocked on async calls",
        "Five packing stations run on a thread each, which the program started. Each asks for a label with " +
        "CarrierLabels.Request, which blocks on RequestAsync(...).GetAwaiter().GetResult(), and the carrier does not answer: " +
        "all five stand still. Three clerks fill in customs forms on a thread each, with CustomsForms.Fetch, which waits for " +
        "FetchAsync in a helper, Blocking.Run. Two threads of the pool read the lists of two lorries in Manifests.Load, a loop " +
        "over ToBlockingEnumerable, which blocks until the async stream gives the next line. Nothing is queued to the pool, so " +
        "it does not starve.",
        "sync-over-async",
        ArrangeStations);

    public static OwnThreadsOnTasksScenario WorkAndSignals { get; } = new(
        "own-threads-on-work",
        "Nine threads of the program's own that wait for work, a signal and an async loop through tasks (trap)",
        "Four conveyor belts run on a thread each and block on the task of a TaskCompletionSource until the hall opens: a " +
        "signal in the form of a task. Two sorting tables, a thread each too, give work to the thread pool and wait for " +
        "it in Task.WaitAll. Three lanes of the returns desk run on a thread each, which blocks on the lane's async loop from " +
        "start to end. Each of these threads is there to wait, so a sync-over-async finding is a false positive.",
        "none",
        ArrangeBeltsAndTables);

    public override string Name { get; } = name;

    public override string Title { get; } = title;

    public override string Description { get; } = description;

    public override string Problem { get; } = problem;

    public override IReadOnlyList<string> TrapFor => Problem == "none" ? ["sync-over-async"] : [];

    public override bool HasAsyncMethods => true;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        facts["blocking"] is not JsonArray blocking ? [] : [.. blocking.Append(facts["poolBlocking"]).Select(b => new ExpectedFinding(Problem, [Subject.Method(b!["method"]!.GetValue<string>())]))];

    public override JsonObject Arrange(ScenarioContext context) => _arrange();

    private static JsonObject ArrangeStations()
    {
        var labels = new CarrierLabels();
        var forms = new CustomsForms();
        var manifests = new Manifests();
        List<Thread> stations = Start("Packing station", Stations, new PackingStation(labels).Pack);
        List<Thread> clerks = Start("Customs clerk", Clerks, forms.Fill);
        for (int lorry = 1; lorry <= Lorries; lorry++)
        {
            int number = lorry;
            _ = Task.Run(() => manifests.Load(number));
        }

        ScenarioContext.WaitUntil(
            () => labels.Requests == Stations && forms.Requests == Clerks && manifests.Loading == Lorries && stations.Concat(clerks).All(Waits),
            "every station waits for a label, every clerk for a form and every list for its next line");
        ScenarioContext.WaitUntilPoolIsQuiet();
        return new JsonObject
        {
            ["blocking"] = new JsonArray(
                Blocked("CarrierLabels.Request", "CarrierLabels.RequestAsync", stations),
                Blocked("CustomsForms.Fetch", "CustomsForms.FetchAsync", clerks)),
            ["poolBlocking"] = new JsonObject { ["method"] = Namespace + "Manifests.Load", ["threads"] = Lorries },
        };

        static JsonObject Blocked(string method, string asyncForm, List<Thread> threads) =>
            new() { ["method"] = Namespace + method, ["asyncForm"] = Namespace + asyncForm, ["ownThreads"] = Ids(threads) };
    }

    private static JsonObject ArrangeBeltsAndTables()
    {
        // The pool starts a thread for each chute, so that it does not starve on a machine with few processors.
        ThreadPool.GetMinThreads(out _, out int completionPortThreads);
        ThreadPool.SetMinThreads(MinimumPoolThreads, completionPortThreads);
        List<Thread> belts = Start("Conveyor belt", Belts, new ConveyorBelts().Run);
        List<Thread> tables = Start("Sorting table", Tables, SortingTables.Sort);
        List<Thread> lanes = Start("Returns lane", Lanes, new ReturnsLane().Open);
        ScenarioContext.WaitUntil(
            () => belts.All(Waits) && tables.All(Waits) && lanes.All(Waits) && ThreadPool.PendingWorkItemCount == 0,
            "every belt, table and lane waits, and nothing is queued");
        return new JsonObject
        {
            ["waitingMethods"] = new JsonObject
            {
                [Namespace + "ConveyorBelts.Run"] = Ids(belts),
                [Namespace + "SortingTables.Sort"] = Ids(tables),
                [Namespace + "ReturnsLane.Open"] = Ids(lanes),
            },
        };
    }

    private static List<Thread> Start(string name, int count, Action run) =>
        [.. Enumerable.Range(1, count).Select(i => ScenarioContext.StartThread($"{name} {i}", run))];

    private static JsonArray Ids(IEnumerable<Thread> threads) => [.. threads.Select(static t => (JsonNode)t.ManagedThreadId)];

    private static bool Waits(Thread thread) => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0;
}
