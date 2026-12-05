// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Control case: a healthy process with nothing wrong.</summary>
internal sealed class IdleScenario : Scenario
{
    public override string Name => "idle";

    public override string Title => "Healthy idle process (control)";

    public override string Description =>
        "A process that starts a worker thread waiting for work and does nothing else. " +
        "There is no problem to find; any finding on this dump is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var work = new ManualResetEventSlim();
        ScenarioContext.StartThread("Worker", () => work.Wait());
        return [];
    }
}
