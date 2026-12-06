// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Closed widgets stay reachable through a static event they never unsubscribed from.</summary>
internal sealed class EventHandlerLeakScenario : Scenario
{
    private const int Widgets = 20_000;

    public override string Name => "event-handler-leak";

    public override string Title => "Memory leak through a static event subscription";

    public override string Description =>
        "Each PriceWidget subscribes to the static PriceFeed.PriceChanged event and owns a 4 KB buffer. " +
        "Close() releases nothing and never unsubscribes, so all 20,000 closed widgets stay reachable " +
        "from the event's delegate and are never collected.";

    public override string Problem => "memory-leak";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Type(facts["leakedType"]!.GetValue<string>()), Subject.Field(facts["retainedBy"]!.GetValue<string>())])];

    // The event's invocation list also grows with every widget, so a growth finding is true too.
    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
    [
        new("large-retention", [Subject.Field(facts["retainedBy"]!.GetValue<string>())]),
        new("memory-growth", [Subject.Field(facts["retainedBy"]!.GetValue<string>())]),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On a thread that ends, so no live stack can keep a stale address of a widget that a conservative scan reads.
        ScenarioContext.StartThread("PriceWidgets", () =>
        {
            for (int i = 0; i < Widgets; i++)
            {
                new Pricing.PriceWidget().Close();
            }
        }).Join();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        return new JsonObject
        {
            ["leakedType"] = typeof(Pricing.PriceWidget).FullName,
            ["leakedCount"] = Widgets,
            ["bytesPerInstanceAtLeast"] = Pricing.PriceWidget.BufferSize,
            ["retainedBy"] = "DumpMiner.Corpus.Scenarios.Pricing.PriceFeed.PriceChanged",
        };
    }
}
