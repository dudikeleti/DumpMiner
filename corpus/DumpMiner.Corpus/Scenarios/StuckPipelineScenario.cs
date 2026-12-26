// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Belts;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Async calls that wait behind an item that no Dataflow block takes, and for the answer to a question that never left its
/// writer; and a trap in which both only take their time.
/// </summary>
internal sealed class StuckPipelineScenario : Scenario
{
    private const int Deliveries = 7;
    private const int Parcels = 15;
    private const int Weighings = 5;
    private const string Namespace = "DumpMiner.Corpus.Scenarios.Belts.";

    public static readonly StuckPipelineScenario Stuck = new(
        "async-stuck-pipeline",
        "Async calls wait behind a parcel that no block takes, and for answers to text that was never sent",
        "A sorting belt, a Dataflow BufferBlock with room for 20 parcels, is linked to a chute for the north and one for the " +
        "south, each with a filter. The first parcel is for the east: both decline it, so it stays the first for ever, and 6 " +
        "of 7 deliveries wait in Belt.PutAsync for room. And 5 calls of ScaleLink.WeighAsync wrote their question to a " +
        "StreamWriter that nothing flushes and read the scale's answer, which never comes.",
        stuck: true);

    public static readonly StuckPipelineScenario Slow = new(
        "async-slow-pipeline",
        "Async calls wait for a slow chute and for slow scales (trap)",
        "The belt of async-stuck-pipeline with parcels for the north and the south only, whose chutes are full and take an " +
        "hour for each parcel, and 5 weighings whose writer flushes by itself, so that the scales have the question. " +
        "Everything goes on, slowly: an async-hang finding is a false positive.",
        stuck: false);

    private readonly bool _stuck;

    private StuckPipelineScenario(string name, string title, string description, bool stuck)
    {
        Name = name;
        Title = title;
        Description = description;
        _stuck = stuck;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override bool HasAsyncMethods => true;

    public override string Problem => _stuck ? "async-hang" : "none";

    public override IReadOnlyList<string> TrapFor => _stuck ? [] : ["async-hang"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => _stuck
        ?
        [
            new(Problem, [Subject.Method(Namespace + "Belt.PutAsync"), Subject.Field(Namespace + "Belt._parcels")]),
            new(Problem, [Subject.Method(Namespace + "ScaleLink.WeighAsync")]),
        ]
        : [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        ScenarioContext.StartThread("SortingHall", () =>
        {
            var belt = new Belt(TimeSpan.FromHours(1), chuteCapacity: 2);
            Belt.All.Add(belt);
            string[] zones = [.. Enumerable.Range(0, Parcels).Select(i => _stuck && i == 0 ? "east" : i % 2 == 0 ? "north" : "south")];
            for (int i = 0; i < Deliveries; i++)
            {
                Belt.InFlight.Add(belt.PutAsync(i, zones));
            }

            for (int i = 0; i < Weighings; i++)
            {
                ScaleLink.InFlight.Add(ScaleLink.Open(autoFlush: !_stuck).WeighAsync(i));
            }
        }).Join();
        ScenarioContext.WaitUntilPoolIsQuiet();
        GC.Collect();
        return new JsonObject
        {
            ["putMethod"] = Namespace + "Belt.PutAsync",
            ["weighMethod"] = Namespace + "ScaleLink.WeighAsync",
            ["deliveriesWaiting"] = Belt.InFlight.Count(static t => !t.IsCompleted),
            ["parcelsOnBelt"] = Belt.All[0].Waiting,
            ["weighingsWaiting"] = ScaleLink.InFlight.Count(static t => !t.IsCompleted),
        };
    }
}
