// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.PartsList;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Control case: objects that libraries keep in structures whose parts all reference each other, so that a short chain of
/// references from a root names nothing of the program.
/// </summary>
internal sealed class KeptPartsScenario : Scenario
{
    // Enough elements that the document is most of the heap. An element references the one after it, and a check that walks
    // such a chain of all of them for each takes minutes.
    private const int Sections = 80;
    private const int PartsInSection = 1_000;
    private const string Namespace = "DumpMiner.Corpus.Scenarios.PartsList.";

    public override string Name => "kept-parts";

    public override string Title => "A document kept by one of its elements, and other holders that are hard to name (control)";

    public override string Description =>
        "A thread reads a parts list of 80,000 parts in 80 sections and keeps a Leaflet, whose Address is one element of the document. An element references its document and all " +
        "of its elements, so the whole document stays, and the thread's stack references another element of it too. Four more objects are kept in a static ThreadLocal, in a ConcurrentBag, in a " +
        "DataTable and in an ArraySegment that is a variable of an async method. Each has a text that no other object has. There is no problem that a rule looks for; any finding on this dump is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var read = new ManualResetEventSlim();
        ScenarioContext.StartThread("Reader", () => Leaflet.ReadAndWait(Sections, PartsInSection, "element", read));
        read.Wait();

        Workbench.Notes.Value = [Text("thread-local")];
        InkStore.Instance.Return(Text("bag"));
        PriceGrid.Instance.Add(Text("table"));
        Workbench.Printing.Add(Workbench.PrintAsync(new ArraySegment<string>([Text("variable")])));
        ScenarioContext.WaitUntilPoolIsQuiet();
        GC.Collect();
        return new JsonObject
        {
            ["sections"] = Sections,
            ["parts"] = Sections * PartsInSection,
            ["documentIn"] = $"{Namespace}{nameof(Leaflet)}.{nameof(Leaflet.Address)}",

            // The text of the object that each holder keeps ends with the name here.
            ["places"] = new JsonObject
            {
                ["element"] = $"{Namespace}{nameof(Leaflet)}.{nameof(Leaflet.Address)}",
                ["thread-local"] = $"{Namespace}{nameof(Workbench)}.{nameof(Workbench.Notes)}",
                ["bag"] = $"{Namespace}{nameof(InkStore)}._spare",
                ["table"] = $"{Namespace}{nameof(PriceGrid)}._prices",
                ["variable"] = $"the variable pages of {Namespace}{nameof(Workbench)}.{nameof(Workbench.PrintAsync)}",
            },
        };
    }

    private static string Text(string holder) => $"kept by a part: {holder}";
}
