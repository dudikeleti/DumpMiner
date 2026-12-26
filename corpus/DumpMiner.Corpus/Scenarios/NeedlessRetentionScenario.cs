// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Surveys;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Memory that nobody meant to keep, and a trap in which the same objects keep what is still used.</summary>
internal sealed class NeedlessRetentionScenario : Scenario
{
    private const int Points = 3_000_000;
    private const int PointsLeft = 12;
    private const int Megabytes = 24;
    private const int Parcels = 110_000;
    private const string Namespace = "DumpMiner.Corpus.Scenarios.Surveys.";

    public static readonly NeedlessRetentionScenario Needless = new(
        "needless-retention",
        "An emptied list, a context, an exception and an element that each keep 20 MiB alive",
        "A survey office keeps four things it has no more use for. Field.Points had 3 million points and has 12, but the list " +
        "keeps its array. The first upload started CleanUp.RunAsync, whose execution context still carries the Upload in an " +
        "AsyncLocal. Store.LastError keeps an exception for its message, and with it the batch that failed. Sheet.Title keeps " +
        "one XElement, whose parent leads to the whole document.",
        needless: true);

    public static readonly NeedlessRetentionScenario InUse = new(
        "retention-in-use",
        "A list, a context, an exception and an element around memory that is still used (trap)",
        "The survey office of needless-retention while it works: Field.Points uses 1 of its 3 million places in three, the " +
        "upload belongs to a request that still waits for the archive, the batch of Store.LastError is to be stored again, and " +
        "Sheet keeps the document as well as its title. All of it is used: a large-retention finding may say which field " +
        "holds how much, but not that the memory is there for nothing.",
        needless: false);

    private readonly bool _needless;

    private NeedlessRetentionScenario(string name, string title, string description, bool needless)
    {
        Name = name;
        Title = title;
        Description = description;
        _needless = needless;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override bool HasAsyncMethods => true;

    public override string Problem => _needless ? "large-retention" : "none";

    public override IReadOnlyList<string> TrapFor => _needless ? [] : ["large-retention"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => _needless
        ?
        [
            new(Problem, [Subject.Field(Namespace + "Field.Points")]),
            new(Problem, [Subject.Type(Namespace + "Upload")]),
            new(Problem, [Subject.Field(Namespace + "Store.LastError"), Subject.Type(Namespace + "StoreFailedException")]),
            new(Problem, [Subject.Field(Namespace + "Sheet.Title")]),
        ]
        : [];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) => _needless
        ? []
        :
        [
            new("large-retention", [Subject.Field(Namespace + "Field.Points")]),
            new("large-retention", [Subject.Field(Namespace + "Store.Main")]),
            new("large-retention", [Subject.Field(Namespace + "Sheet.Current")]),
        ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        ScenarioContext.StartThread("Survey", () =>
        {
            for (int i = 0; i < Points; i++)
            {
                Field.Points.Add(new Fix(i, -i));
            }

            int left = _needless ? PointsLeft : Points / 3;
            Field.Points.RemoveRange(left, Points - left);
            if (_needless)
            {
                Upload.TakeInAsync("harbour.csv", Megabytes << 20).Wait();
            }
            else
            {
                Requests.Add(Upload.ArchiveAsync("harbour.csv", Megabytes << 20, Archive.Task));
            }

            var batch = new Batch(17, Megabytes << 20);
            Store.Main.Save(batch);
            Store.Main.Again = _needless ? null : batch;
            Sheet.Current.Open(Parcels, keepDocument: !_needless);
        }).Join();
        ScenarioContext.WaitUntilPoolIsQuiet();
        GC.Collect();
        return new JsonObject
        {
            ["points"] = Field.Points.Count,
            ["roomForPoints"] = Field.Points.Capacity,
            ["uploadBytes"] = Megabytes << 20,
            ["batchBytes"] = Megabytes << 20,
            ["parcels"] = Parcels,
        };
    }

    /// <summary>The requests that are served.</summary>
    private static List<Task> Requests { get; } = [];

    /// <summary>Set once the archive has the uploads.</summary>
    private static TaskCompletionSource Archive { get; } = new();
}
