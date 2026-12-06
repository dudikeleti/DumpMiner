// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Telemetry;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap: a service handles many requests between dumps but keeps a fixed amount of state.</summary>
internal sealed class SteadyStateSeries : Series
{
    private const int RequestsPerStep = 20_000;

    public override string Name => "steady-state";

    public override string Title => "Busy service with a fixed amount of state (trap)";

    public override string Description =>
        "RequestProcessor handles 20,000 requests in each step. Each request allocates short-lived strings and a list, and " +
        "leaves a RequestSummary in a ring of 1,000 that overwrites the oldest. The live objects are replaced, never " +
        "added: every dump holds the same number of summaries, so nothing grows. Garbage from the last requests may " +
        "still be in the heap when the process is dumped.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Grown(JsonObject facts) => [];

    public override JsonObject Step(int step)
    {
        for (int i = 0; i < RequestsPerStep; i++)
        {
            RequestProcessor.Handle();
        }

        return new JsonObject
        {
            ["summaryType"] = typeof(RequestSummary).FullName,
            ["kept"] = RequestProcessor.Kept,
            ["retainedBy"] = "DumpMiner.Corpus.Scenarios.Telemetry.RequestProcessor.Recent",
            ["handled"] = RequestProcessor.Handled,
        };
    }
}
