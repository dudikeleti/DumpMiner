// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Closed views stay reachable through an instance event of a singleton they never unsubscribed from.</summary>
internal sealed class SingletonEventLeakScenario : Scenario
{
    private const int Views = 20_000;

    public override string Name => "singleton-event-leak";

    public override string Title => "Memory leak through an event of a singleton";

    public override string Description =>
        "Each ReportView subscribes to the Changed event of the SettingsService singleton and owns a 4 KB buffer. " +
        "Close() never unsubscribes, so all 20,000 closed views stay reachable. Unlike event-handler-leak, the event " +
        "is an instance field: the static root is SettingsService.Instance, and the field that holds the views is " +
        "SettingsService.Changed.";

    public override string Problem => "memory-leak";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Type(facts["leakedType"]!.GetValue<string>()), Subject.Field(facts["retainedBy"]!.GetValue<string>())])];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
    [
        new("large-retention", [Subject.Field(facts["retainedBy"]!.GetValue<string>())]),
        new("large-retention", [Subject.Field(facts["root"]!.GetValue<string>())]),
        new("memory-growth", [Subject.Field(facts["retainedBy"]!.GetValue<string>())]),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On a thread that ends, so no live stack can keep a stale address of a view that a conservative scan reads.
        ScenarioContext.StartThread("ReportViews", () =>
        {
            for (int i = 0; i < Views; i++)
            {
                new Settings.ReportView().Close();
            }
        }).Join();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        return new JsonObject
        {
            ["leakedType"] = typeof(Settings.ReportView).FullName,
            ["leakedCount"] = Views,
            ["bytesPerInstanceAtLeast"] = Settings.ReportView.BufferSize,
            ["retainedBy"] = "DumpMiner.Corpus.Scenarios.Settings.SettingsService.Changed",
            ["root"] = "DumpMiner.Corpus.Scenarios.Settings.SettingsService.Instance",
        };
    }
}
