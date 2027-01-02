// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Dispatch;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A program raised the thread pool's minimum, so the pool started a thread for each of many items of work.</summary>
internal sealed class ManyPoolThreadsScenario(string name, string title, string description, string problem, Func<JsonObject> arrange) : Scenario
{
    private const int Stores = 80;
    private const int MinimumThreads = 120;

    private const string Namespace = "DumpMiner.Corpus.Scenarios.Dispatch.";

    private readonly Func<JsonObject> _arrange = arrange;

    public static ManyPoolThreadsScenario Blocked { get; } = new(
        "unlimited-parallel-loop",
        "A Parallel.ForEach without a limit over calls that block",
        "SalesImport.ImportAll downloads the sales of 80 stores with synchronous HttpClient calls in a Parallel.ForEach " +
        "without MaxDegreeOfParallelism. The program raised the thread pool's minimum to 120 threads to make it faster, so " +
        "the pool starts a thread for each store at once, and the service that they ask does not answer: some 80 threads do " +
        "nothing but wait in SalesImport.Download. Nothing is queued, so the pool does not starve.",
        "excessive-threads",
        ArrangeBlocked);

    public static ManyPoolThreadsScenario Idle { get; } = new(
        "idle-pool-threads",
        "80 idle threads of the thread pool after a burst of work (trap)",
        "The program raised the thread pool's minimum to 120 threads, and 80 short totals ran at once, each on a thread of " +
        "its own. They are done, and the pool keeps the threads for the next work: they wait for work, not in a call of the " +
        "program, so an excessive-threads finding is a false positive.",
        "none",
        ArrangeIdle);

    public override string Name { get; } = name;

    public override string Title { get; } = title;

    public override string Description { get; } = description;

    public override string Problem { get; } = problem;

    public override IReadOnlyList<string> TrapFor => Problem == "none" ? ["excessive-threads"] : [];

    // The pool ends a thread that is idle for 20 seconds; these stay until the dump is written.
    public override IReadOnlyDictionary<string, string> ProcessEnvironment { get; } = new Dictionary<string, string>
    {
        ["DOTNET_ThreadPool_ThreadTimeoutMs"] = "-1",
    };

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        facts["blockingMethod"] is { } method ? [new ExpectedFinding(Problem, [Subject.Method(method.GetValue<string>())])] : [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        ThreadPool.GetMinThreads(out _, out int completionPortThreads);
        ThreadPool.SetMinThreads(MinimumThreads, completionPortThreads);
        return _arrange();
    }

    private static JsonObject ArrangeBlocked()
    {
        var server = new SalesServer();
        var import = new SalesImport(server.EndPoint);
        ScenarioContext.StartThread("Sales import", () => import.ImportAll(Stores));
        ScenarioContext.WaitUntil(() => import.Downloads == Stores && server.Requests == Stores, "every store was asked for its sales");
        return new JsonObject
        {
            ["blockingMethod"] = Namespace + "SalesImport.Download",
            ["loopMethod"] = Namespace + "SalesImport.ImportAll",
            ["stores"] = Stores,
            ["minimumThreads"] = MinimumThreads,
        };
    }

    private static JsonObject ArrangeIdle()
    {
        var allStarted = new Barrier(Stores);
        for (int i = 0; i < Stores; i++)
        {
            ThreadPool.QueueUserWorkItem(SalesTotals.Add, allStarted);
        }

        // The pool counts a thread that waits for work in ThreadCount until it ends.
        ScenarioContext.WaitUntil(static () => SalesTotals.Added == Stores && ThreadPool.PendingWorkItemCount == 0 && ThreadPool.ThreadCount >= Stores, "the totals are done");
        return new JsonObject
        {
            ["idleThreads"] = Stores,
            ["minimumThreads"] = MinimumThreads,
        };
    }
}
