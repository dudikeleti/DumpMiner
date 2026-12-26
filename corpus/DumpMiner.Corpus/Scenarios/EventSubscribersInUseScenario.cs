// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap for leak rules: subscribers of several events, all in use, some of them held only by other events.</summary>
internal sealed class EventSubscribersInUseScenario : Scenario
{
    private const int Count = 1_000;

    private const string Namespace = "DumpMiner.Corpus.Scenarios.Editing.";

    public override string Name => "event-subscribers-in-use";

    public override string Title => "Subscribers of several events, all in use (trap)";

    public override string Description =>
        "The editor of event-leak-shapes with nothing closed: 1,000 Tabs, which listen to two events, and 1,000 Previews, " +
        "which listen with lambdas, are in Editor.Open. Thread Search runs a search whose 1,000 hits listen to the theme " +
        "and to the event that ends the search, which unsubscribes them; only the thread's stack holds the search. 1,000 " +
        "LineColors listen to the theme and to the line they color, and all the lines are in Document.Lines. One " +
        "ExportMonitor lives only through the clock's event, and holds the 1,000 exports that run, which listen to the " +
        "clock too. Three async methods of NextFonts have 1,000 calls each that wait for the next change of the fonts, " +
        "which completes a TaskCompletionSource, releases a semaphore or completes the source of a FontChange; only the " +
        "event leads to these calls. A memory-leak finding is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["memory-leak"];

    public override bool HasAsyncMethods => true;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        using var found = new ManualResetEventSlim();

        // Never set: the search runs until the process is dumped.
        var finish = new ManualResetEventSlim();
        Thread search = ScenarioContext.StartThread("Search", () => Editing.Search.Run(Count, found, finish));
        found.Wait();
        ScenarioContext.WaitUntil(() => (search.ThreadState & ThreadState.WaitSleepJoin) != 0, "the search waits");

        ScenarioContext.StartThread("Editor", () =>
        {
            var monitor = new Editing.ExportMonitor();
            for (int i = 0; i < Count; i++)
            {
                Editing.Editor.Open.Add(new Editing.Tab());
                Editing.Editor.Open.Add(new Editing.Preview($"document {i}"));
                var line = new Editing.Line();
                Editing.Document.Lines.Add(line);
                _ = new Editing.LineColors(line);
                monitor.Start();
                _ = Editing.NextFonts.WaitWithSource(i);
                _ = Editing.NextFonts.WaitWithSemaphore(i);
                _ = Editing.NextFonts.WaitWithObject(i);
            }
        }).Join();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        return new JsonObject
        {
            ["openViews"] = Namespace + "Editor.Open",
            ["lines"] = Namespace + "Document.Lines",
            ["searchThread"] = search.ManagedThreadId,
            ["searchMethod"] = Namespace + "Search.Run",
            ["searchType"] = typeof(Editing.Search).FullName,
            ["monitorType"] = typeof(Editing.ExportMonitor).FullName,
            ["monitorEvent"] = Namespace + "Clock.Ticked",
            ["themeEvent"] = Namespace + "Theme.Changed",
            ["asyncMethods"] = new JsonArray(Namespace + "NextFonts.WaitWithSource", Namespace + "NextFonts.WaitWithSemaphore", Namespace + "NextFonts.WaitWithObject"),
            ["countOfEach"] = Count,
            ["types"] = new JsonObject
            {
                ["tab"] = typeof(Editing.Tab).FullName,
                ["preview"] = typeof(Editing.Preview).FullName,
                ["hit"] = typeof(Editing.Hit).FullName,
                ["lineColors"] = typeof(Editing.LineColors).FullName,
                ["export"] = typeof(Editing.Export).FullName,
            },
        };
    }
}
