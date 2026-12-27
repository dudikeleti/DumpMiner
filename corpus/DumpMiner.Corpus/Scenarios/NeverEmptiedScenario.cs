// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Motorways;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Collections that do not count their changes and from which no code takes anything out, and a trap in which some does.</summary>
internal sealed class NeverEmptiedScenario : Scenario
{
    // 2,200 pictures of 8 KiB are 17.2 MiB, just above the least that a memory-growth finding is about.
    private const int Passages = 2_200;
    private const string Namespace = "DumpMiner.Corpus.Scenarios.Motorways.";

    public static readonly NeverEmptiedScenario Growing = new(
        "never-emptied-tables",
        "Concurrent, immutable and data tables that no code takes anything out of",
        "A toll road keeps each passage it saw, with a picture of 8 KiB, in four places: a static ConcurrentDictionary that " +
        "keeps it from billing one twice, an ImmutableList in a state that each passage makes a new one of, a DataTable of " +
        "disputes that keeps the settled ones, and a cache whose Forget method nothing calls. None of these collections " +
        "tells whether anything ever left it; only the program's code does.",
        emptied: false);

    public static readonly NeverEmptiedScenario Emptied = new(
        "emptied-tables",
        "As large tables that code empties, fills once or keeps from growing on (trap)",
        "The toll road of never-emptied-tables, corrected in eight ways: a caller takes items out of a table that a property " +
        "gives it, a second object has the table and empties it, a timer gets the table as its state and clears it, a sample " +
        "takes no more items than it needs, an immutable list starts anew each day, a library calls the handler that clears " +
        "a page's table, one table is loaded once when the program starts, and one goes with the shift that it belongs to. " +
        "A memory-growth finding is a false positive.",
        emptied: true);

    // The field that holds each growing collection, with the method that adds to it.
    private static readonly Dictionary<string, string> s_addedBy = new()
    {
        ["Road.Seen"] = "Road.Record",
        ["DayState.Passages"] = "DayBook.Enter",
        ["PictureCache._pictures"] = "PictureCache.Get",
        ["Disputes._open"] = "Disputes.Open",
    };

    private readonly bool _emptied;

    private NeverEmptiedScenario(string name, string title, string description, bool emptied)
    {
        Name = name;
        Title = title;
        Description = description;
        _emptied = emptied;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _emptied ? "none" : "memory-growth";

    public override IReadOnlyList<string> TrapFor => _emptied ? ["memory-growth"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => _emptied
        ? []
        : [.. s_addedBy.Keys.Select(f => new ExpectedFinding(Problem, [Subject.Field(Namespace + f)]))];

    // Large, but bounded. What holds it may be named.
    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => _emptied
        ? [.. ((string[])["Archive", "Lane", "Spool", "Sample", "Book", "Page", "Examples", "Shift"]).Select(static f => new ExpectedFinding("large-retention", [Subject.Field($"{Namespace}CarefulRoad.{f}")]))]
        : [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        // On a thread of its own, so that no stack is left that holds a passage.
        ScenarioContext.StartThread("Cameras", _emptied ? Empty : Fill).Join();
        GC.Collect();
        return _emptied
            ? new JsonObject
            {
                ["passages"] = Passages,
                ["counts"] = new JsonArray(CarefulRoad.Archive.Passages.Count, CarefulRoad.Lane.Count, CarefulRoad.Spool.Count, CarefulRoad.Sample.Count, CarefulRoad.Book.Count, CarefulRoad.Page.Count, CarefulRoad.Examples!.Count, CarefulRoad.Shift.Count),
            }
            : new JsonObject
            {
                ["passages"] = Passages,
                ["counts"] = new JsonArray(Road.Recorded, Road.Book.Count, Road.Pictures.Count, Road.Disputes.Count),
                ["addedBy"] = new JsonObject(s_addedBy.Select(static a => KeyValuePair.Create(Namespace + a.Key, (JsonNode?)JsonValue.Create(Namespace + a.Value)))),
                ["neverCalled"] = $"{Namespace}PictureCache.Forget",
            };
    }

    private static void Fill()
    {
        for (int i = 0; i < Passages; i++)
        {
            Road.Record(new Passage(i));
            Road.Book.Enter(new Passage(i));
            Road.Pictures.Get(i);
            Road.Disputes.Open(new Passage(i));
            Road.Disputes.Settle(i);
        }
    }

    private static void Empty()
    {
        CarefulRoad.Examples = new ExampleBook();
        CarefulRoad.Examples.Load(Enumerable.Range(0, Passages).Select(static i => new Passage(i)));

        // One round before the one that the dump shows, so that each way to empty a table has run.
        for (int round = 0; round < 2; round++)
        {
            for (int i = 0; i < Passages; i++)
            {
                Archive.Bill(CarefulRoad.Archive, i);
            }

            CarefulRoad.Lane.Close();
            CarefulRoad.Book.StartDay();
            typeof(StatusPage).GetMethod("OnReset")!.Invoke(CarefulRoad.Page, null);
            CarefulRoad.StartShift();
            for (int i = 0; i < Passages; i++)
            {
                CarefulRoad.Archive.Add(new Passage(i));
                CarefulRoad.Lane.Add(new Passage(i));
                CarefulRoad.Spool.Add(new Passage(i));
                CarefulRoad.Sample.Offer(new Passage(i));
                CarefulRoad.Book.Enter(new Passage(i));
                CarefulRoad.Page.Show(new Passage(i));
                CarefulRoad.Shift.Add(new Passage(i));
            }
        }
    }
}
