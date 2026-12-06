// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Dashboards;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Closed tiles pile up behind a static event, more with every step; the fix unsubscribes them.</summary>
internal sealed class EventSubscriberGrowthSeries : Series
{
    private const int OpenTiles = 200;
    private const int ClosedPerStep = 2000;

    public override string Name => "event-subscriber-growth";

    public override string Title => "Closed tiles pile up behind a static event";

    public override string Description =>
        "A board keeps 200 open TileWidgets, each subscribed to the static ThemeManager.ThemeChanged event and owning a " +
        "4 KB image. Every step opens and closes 2,000 more tiles, and Close() never unsubscribes, so each dump holds " +
        "2,000 more closed tiles than the one before. The last dump is taken after the fix: the closed tiles are removed " +
        "from the event and collected, and only the 200 open ones remain.";

    public override string Problem => "memory-leak";

    public override bool HasFix => true;

    public override IReadOnlyList<ExpectedFinding> Grown(JsonObject facts) =>
        [new(Problem, [Subject.Type(Fact(facts, "leakedType")), Subject.Field(Fact(facts, "retainedBy"))])];

    public override JsonObject Step(int step)
    {
        // On a thread that ends, so the stack that built the tiles, full of their addresses, is not in the dump.
        ScenarioContext.StartThread("Tiles", () =>
        {
            if (step == 1)
            {
                for (int i = 0; i < OpenTiles; i++)
                {
                    Board.Open.Add(new TileWidget());
                }
            }

            for (int i = 0; i < ClosedPerStep; i++)
            {
                new TileWidget().Close();
            }
        }).Join();

        Collect();
        return Facts(closedTiles: step * ClosedPerStep);
    }

    public override JsonObject Fix()
    {
        ThemeManager.DetachClosedTiles();
        Collect();
        return Facts(closedTiles: 0);
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static JsonObject Facts(int closedTiles) => new()
    {
        ["leakedType"] = typeof(TileWidget).FullName,
        ["retainedBy"] = "DumpMiner.Corpus.Scenarios.Dashboards.ThemeManager.ThemeChanged",
        ["openTiles"] = OpenTiles,
        ["closedTiles"] = closedTiles,
    };
}
