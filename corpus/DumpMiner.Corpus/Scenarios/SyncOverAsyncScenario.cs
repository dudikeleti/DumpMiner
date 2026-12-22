// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Thread-pool work items block synchronously on a task that never completes.</summary>
internal sealed class SyncOverAsyncScenario(
    string name,
    string title,
    string description,
    Func<Task<decimal>, decimal> handleRequest,
    string blockingMethod) : Scenario
{
    private const int WorkItems = 32;
    private const int MinimumBlocked = 8;

    private readonly Func<Task<decimal>, decimal> _handleRequest = handleRequest;
    private readonly string _blockingMethod = blockingMethod;

    public static SyncOverAsyncScenario GetResult { get; } = new(
        "sync-over-async",
        "Thread-pool threads blocked on async work (sync over async)",
        "Request handlers run on the thread pool and call QuoteClient.GetQuote, which blocks on " +
        "GetQuoteAsync(...).GetAwaiter().GetResult(). The downstream call never completes, so every " +
        "thread that picks up a request blocks, and the pool keeps injecting threads that block too.",
        Quotes.QuoteClient.GetQuote,
        "DumpMiner.Corpus.Scenarios.Quotes.QuoteClient.GetQuote");

    public static SyncOverAsyncScenario Result { get; } = new(
        "sync-over-async-result",
        "Thread-pool threads blocked on Task.Result",
        "The requests of the sync-over-async case, but QuoteClient.GetIndicativeQuote blocks by reading " +
        "GetQuoteAsync(...).Result. The waiting frames on the stack are Task's, not TaskAwaiter's.",
        Quotes.QuoteClient.GetIndicativeQuote,
        "DumpMiner.Corpus.Scenarios.Quotes.QuoteClient.GetIndicativeQuote");

    public override string Name { get; } = name;

    public override string Title { get; } = title;

    public override string Description { get; } = description;

    public override bool HasAsyncMethods => true;

    public override string Problem => "sync-over-async";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Method(facts["blockingMethod"]!.GetValue<string>())])];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => [new("thread-pool-starvation", [])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var downstream = new TaskCompletionSource<decimal>(TaskCreationOptions.RunContinuationsAsynchronously);
        for (int i = 0; i < WorkItems; i++)
        {
            ThreadPool.QueueUserWorkItem(_ => _handleRequest(downstream.Task));
        }

        // A thread is listed before it blocks, so the dump waits until each listed one waits: one caught in between
        // would be a running worker that no task holds.
        Thread[] blocked = [];
        ScenarioContext.WaitUntil(
            () => (blocked = [.. Quotes.QuoteClient.Blocked]).Length >= MinimumBlocked && blocked.All(Waits),
            $"{MinimumBlocked} pool threads are blocked");
        return new JsonObject
        {
            ["blockingMethod"] = _blockingMethod,
            ["queuedWorkItems"] = WorkItems,
            ["minimumBlockedThreads"] = blocked.Length,
        };
    }

    private static bool Waits(Thread thread) => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0;
}
