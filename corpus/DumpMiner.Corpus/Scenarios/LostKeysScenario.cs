// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Fares;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Tables that only grow because no key ever matches an earlier one, and a trap whose keys do match.</summary>
internal sealed class LostKeysScenario : Scenario
{
    private const int Requests = 3_000;
    private const int Stations = 6;
    private const int Lines = 3_000;

    private const string Schedules = "DumpMiner.Corpus.Scenarios.Fares.Remembered.Schedules";
    private const string Itineraries = "DumpMiner.Corpus.Scenarios.Fares.Remembered.Itineraries";

    public static readonly LostKeysScenario Lost = new(
        "lost-keys",
        "Caches in which no key matches an earlier one",
        "A station remembers what it worked out in two dictionaries. Remembered.Schedules is asked 3,000 times for the " +
        "schedules of 30 routes with a new Route each time, a class without Equals, so each request adds an entry. " +
        "Remembered.Itineraries has a class without Equals as its key too, a Visitor, and 3,000 visitors have left " +
        "Visitor.Present: nothing but the dictionary references them, so nothing can look their entries up. Each " +
        "dictionary keeps 8 KiB for each entry.",
        trap: false);

    public static readonly LostKeysScenario Matching = new(
        "matching-keys",
        "Caches whose keys match, or whose keys the program still has (trap)",
        "The station of lost-keys, corrected: the 3,000 timetables of Remembered.Timetables belong to 3,000 different " +
        "lines, whose class is a record, and each of the 3,000 visitors with an entry in Remembered.Itineraries is in " +
        "Visitor.Present. One entry was removed from each table again. Large, but neither grows for the same key: a " +
        "memory-growth finding is a false positive.",
        trap: true);

    private readonly bool _trap;

    private LostKeysScenario(string name, string title, string description, bool trap)
    {
        Name = name;
        Title = title;
        Description = description;
        _trap = trap;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _trap ? "none" : "memory-growth";

    public override IReadOnlyList<string> TrapFor => _trap ? ["memory-growth"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => _trap
        ? []
        :
        [
            new(Problem, [Subject.Field(Schedules), Subject.Type(typeof(Route).FullName!)]),
            new(Problem, [Subject.Field(Itineraries), Subject.Type(typeof(Visitor).FullName!)]),
        ];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [.. facts["tables"]!.AsArray().Select(static t => new ExpectedFinding("large-retention", [Subject.Field(t!.GetValue<string>())]))];

    public override JsonObject Arrange(ScenarioContext context)
    {
        ScenarioContext.StartThread("Station", () =>
        {
            for (int i = 0; i < Requests; i++)
            {
                var visitor = new Visitor(i);
                Visitor.Present.Add(visitor);
                Remembered.ItineraryOf(visitor)[0] = 1;
                if (_trap)
                {
                    Remembered.TimetableOf(Name("stop", i), Name("stop", i + 1))[0] = 1;
                }
                else
                {
                    Remembered.ScheduleOf(Name("station", i % Stations), Name("line", i % (Stations - 1)))[0] = 1;
                }
            }

            if (_trap)
            {
                var gone = new Visitor(Lines);
                _ = Remembered.ItineraryOf(gone);
                Remembered.Itineraries.Remove(gone);
                Remembered.Timetables.Remove(new Line(Name("stop", 0), Name("stop", 1)));
            }
            else
            {
                Visitor.Present.Clear();
            }
        }).Join();
        GC.Collect();

        return new JsonObject
        {
            ["tables"] = new JsonArray(Itineraries, _trap ? "DumpMiner.Corpus.Scenarios.Fares.Remembered.Timetables" : Schedules),
            ["entries"] = new JsonArray(Requests, _trap ? Lines - 1 : Requests),
            ["routes"] = _trap ? 0 : Stations * (Stations - 1),
            ["bytesOfEach"] = Remembered.ScheduleSize,
            ["visitorsPresent"] = _trap ? Requests : 0,
        };

        static string Name(string kind, int number) => string.Create(CultureInfo.InvariantCulture, $"{kind} {number}");
    }
}
