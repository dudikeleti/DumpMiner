// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for leak rules: many objects hang off a static event, but they are in use, not leaked.</summary>
internal sealed class SubscribedWidgetsScenario : Scenario
{
    private const int Widgets = 20_000;

    public override string Name => "subscribed-widgets";

    public override string Title => "Many live event subscribers, not a leak (trap)";

    public override string Description =>
        "The same 20,000 PriceWidgets as event-handler-leak are subscribed to PriceFeed.PriceChanged, but none is " +
        "closed: all of them are on screen, in Dashboard.Open. The event retains as much as in the leak, yet every " +
        "widget is also reachable from the dashboard, so nothing is leaked. A memory-leak finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
    [
        new("large-retention", [Subject.Field(facts["subscribedTo"]!.GetValue<string>())]),
        new("large-retention", [Subject.Field(facts["heldBy"]!.GetValue<string>())]),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        for (int i = 0; i < Widgets; i++)
        {
            Pricing.Dashboard.Open.Add(new Pricing.PriceWidget());
        }

        GC.Collect();

        return new JsonObject
        {
            ["widgetType"] = typeof(Pricing.PriceWidget).FullName,
            ["widgetCount"] = Widgets,
            ["subscribedTo"] = "DumpMiner.Corpus.Scenarios.Pricing.PriceFeed.PriceChanged",
            ["heldBy"] = "DumpMiner.Corpus.Scenarios.Pricing.Dashboard.Open",
        };
    }
}
