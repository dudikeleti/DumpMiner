// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for sync-over-async rules: many requests wait for a slow call, but none of them blocks a thread.</summary>
internal sealed class AwaitingRequestsScenario : Scenario
{
    private const int Requests = 32;

    private static TaskCompletionSource<decimal>? s_downstream;

    public override string Name => "awaiting-requests";

    public override string Title => "Requests awaiting a slow call without blocking (trap)";

    public override string Description =>
        "32 requests run QuoteClient.HandleRequestAsync, which awaits the same downstream call as the " +
        "sync-over-async case, but asynchronously. No thread waits for it: the requests exist only as state " +
        "machines on the heap, and the thread pool is idle. Sync-over-async or starvation findings are false positives.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["sync-over-async"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // A real downstream call is kept alive by its pending I/O; this one by a static field.
        var downstream = s_downstream = new TaskCompletionSource<decimal>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = Enumerable.Range(0, Requests).Select(_ => Quotes.QuoteClient.HandleRequestAsync(downstream.Task)).ToArray();
        if (requests.Any(r => r.IsCompleted))
        {
            throw new InvalidOperationException("A request completed although the downstream call is still pending.");
        }

        return new JsonObject
        {
            ["awaitingMethod"] = "DumpMiner.Corpus.Scenarios.Quotes.QuoteClient.HandleRequestAsync",
            ["pendingRequests"] = Requests,
        };
    }
}
