// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for sync-over-async rules: many requests wait for a slow call, but none of them blocks a thread.</summary>
internal sealed class AwaitingRequestsScenario : Scenario
{
    private const int Requests = 32;

    // The handle that keeps the downstream call's completion source, as the runtime keeps pending I/O.
    private static GCHandle s_pendingIo;

    public override string Name => "awaiting-requests";

    public override string Title => "Requests awaiting a slow call without blocking (trap)";

    public override string Description =>
        "32 requests run QuoteClient.HandleRequestAsync, which awaits the same downstream call as the " +
        "sync-over-async case, but asynchronously. No thread waits for it: the requests exist only as state " +
        "machines on the heap, and the thread pool is idle. Sync-over-async or starvation findings are false positives.";

    public override bool HasAsyncMethods => true;

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["sync-over-async"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // A real downstream call is kept alive by its pending I/O, which the runtime holds through a GC handle until the
        // operating system completes it; this one by such a handle.
        var downstream = new TaskCompletionSource<decimal>(TaskCreationOptions.RunContinuationsAsynchronously);
        s_pendingIo = GCHandle.Alloc(downstream);
        var requests = Enumerable.Range(0, Requests).Select(_ => Quotes.QuoteClient.HandleRequestAsync(downstream.Task)).ToArray();
        if (requests.Any(r => r.IsCompleted))
        {
            throw new InvalidOperationException("A request completed although the downstream call is still pending.");
        }

        return new JsonObject
        {
            ["pendingIoHandle"] = s_pendingIo.IsAllocated,
            ["awaitingMethod"] = "DumpMiner.Corpus.Scenarios.Quotes.QuoteClient.HandleRequestAsync",
            ["pendingRequests"] = Requests,
        };
    }
}
