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

    public override JsonObject Arrange(ScenarioContext context)
    {
        for (int i = 0; i < Widgets; i++)
        {
            new Pricing.PriceWidget().Close();
        }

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
