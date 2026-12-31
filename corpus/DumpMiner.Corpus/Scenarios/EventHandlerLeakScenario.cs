// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Closed widgets stay reachable through a static event they never unsubscribed from. With <paramref name="serverGC"/> the
/// process runs the server garbage collector, as ASP.NET Core programs do by default, with four heaps where the machine has
/// the processors for them.
/// </summary>
internal sealed class EventHandlerLeakScenario(bool serverGC = false) : Scenario
{
    private const int Widgets = 20_000;

    public override string Name => serverGC ? "event-handler-leak-server-gc" : "event-handler-leak";

    public override string Title => serverGC ? "Memory leak through a static event subscription, under the server garbage collector" : "Memory leak through a static event subscription";

    public override string Description =>
        "Each PriceWidget subscribes to the static PriceFeed.PriceChanged event and owns a 4 KB buffer. " +
        "Close() releases nothing and never unsubscribes, so all 20,000 closed widgets stay reachable " +
        "from the event's delegate and are never collected." +
        (serverGC ? " The process runs the server garbage collector, whose heaps share the widgets." : string.Empty);

    public override string Problem => "memory-leak";

    public override IReadOnlyDictionary<string, string> ProcessEnvironment => serverGC
        ? new Dictionary<string, string> { ["DOTNET_gcServer"] = "1", ["DOTNET_GCHeapCount"] = "4" }
        : NoVariables;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Type(facts["leakedType"]!.GetValue<string>()), Subject.Field(facts["retainedBy"]!.GetValue<string>())])];

    // The event's invocation list also grows with every widget, so a growth finding is true too.
    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("large-retention", [Subject.Field(facts["retainedBy"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        if (GCSettings.IsServerGC != serverGC)
        {
            throw new CorpusException($"Scenario {Name} needs {(serverGC ? "the server" : "the workstation")} garbage collector.");
        }

        // On a thread that ends, so the stack that built them, full of their addresses, is not in the dump.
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
