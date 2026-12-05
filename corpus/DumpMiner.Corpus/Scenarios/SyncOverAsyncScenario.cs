// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Thread-pool work items block synchronously on a task that never completes.</summary>
internal sealed class SyncOverAsyncScenario : Scenario
{
    private const int WorkItems = 32;
    private const int MinimumBlocked = 8;
    private static int s_blocked;

    public override string Name => "sync-over-async";

    public override string Title => "Thread-pool threads blocked on async work (sync over async)";

    public override string Description =>
        "Request handlers run on the thread pool and call QuoteClient.GetQuote, which blocks on " +
        "GetQuoteAsync(...).GetAwaiter().GetResult(). The downstream call never completes, so every " +
        "thread that picks up a request blocks, and the pool keeps injecting threads that block too.";

    public override string Problem => "sync-over-async";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Method(facts["blockingMethod"]!.GetValue<string>())])];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => [new("thread-pool-starvation", [])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var downstream = new TaskCompletionSource<decimal>(TaskCreationOptions.RunContinuationsAsynchronously);
        for (int i = 0; i < WorkItems; i++)
        {
            ThreadPool.QueueUserWorkItem(_ => Quotes.QuoteClient.GetQuote(downstream.Task, ref s_blocked));
        }

        ScenarioContext.WaitUntil(() => Volatile.Read(ref s_blocked) >= MinimumBlocked, $"{MinimumBlocked} pool threads are blocked");
        return new JsonObject
        {
            ["blockingMethod"] = "DumpMiner.Corpus.Scenarios.Quotes.QuoteClient.GetQuote",
            ["queuedWorkItems"] = WorkItems,
            ["minimumBlockedThreads"] = Volatile.Read(ref s_blocked),
        };
    }
}
