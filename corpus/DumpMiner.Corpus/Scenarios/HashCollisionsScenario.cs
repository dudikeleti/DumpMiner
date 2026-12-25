// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.RoutePlanning;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Tables whose keys share a few hash codes, and, as a trap, large tables whose keys do not.</summary>
internal sealed class HashCollisionsScenario : Scenario
{
    private const string Namespace = "DumpMiner.Corpus.Scenarios.RoutePlanning";

    // The look-ups allocate all the time, and the heap of a dump that is written during a collection cannot be walked. On
    // GitHub's machines that was one dump of a hundred. This lets 64 MB pass between two collections; more would leave so
    // much garbage in the dump that each test of the whole heap takes far longer.
    private static readonly Dictionary<string, string> _fewCollections = new() { ["DOTNET_GCgen0size"] = "4000000" };

    private readonly string _description;
    private readonly Func<JsonObject> _arrange;

    private HashCollisionsScenario(string name, string title, string description, string problem, Func<JsonObject> arrange)
    {
        Name = name;
        Title = title;
        Problem = problem;
        _description = description;
        _arrange = arrange;
    }

    /// <summary>A thread looks up struct keys that are hashed by their first field alone.</summary>
    public static HashCollisionsScenario StructKeys { get; } = new(
        "colliding-struct-keys",
        "A dictionary whose struct keys are hashed by their first field alone",
        "TravelTimes keeps the minutes of 8,100 routes by RouteKey, a struct of a depot's name and two zones without a " +
        "GetHashCode of its own. The one it inherits uses the first field alone, and there are four depots, so each " +
        "look-up compares a route with a thousand others. The thread Route planner does nothing but look up routes.",
        "hash-collisions",
        ArrangeStructKeys);

    /// <summary>A set at rest whose keys have a weak hash code, and a concurrent dictionary in use with a weak comparer.</summary>
    public static HashCollisionsScenario HashMethods { get; } = new(
        "colliding-hash-methods",
        "A set and a concurrent dictionary whose own hash methods give few values",
        "RouteMap keeps 40,000 visited cells in a set of GridCell, whose GetHashCode is X ^ Y: 256 values. It also keeps " +
        "1,500 vans by license plate in a ConcurrentDictionary with PlateComparer, whose GetHashCode is the length of the " +
        "plate, the same for all, and which the thread Van tracker looks up all the time. No thread uses the set.",
        "hash-collisions",
        ArrangeHashMethods);

    /// <summary>Trap: large tables whose hash codes spread well enough, and a small one whose hash codes do not.</summary>
    public static HashCollisionsScenario LargeTables { get; } = new(
        "large-hash-tables",
        "Large dictionaries and sets whose hash codes spread, one in use (trap)",
        "DepotTables keeps 20,000 keys in each of four tables: a record struct, a struct hashed by its first field, which " +
        "differs from key to key, a struct without references, which is hashed by all of its bytes, and strings. A fifth " +
        "keeps 18,000 stops hashed by street, of which 18 share a hash code, and a sixth has 300 keys with one hash code " +
        "between them, too few to matter. The thread Parcel sorter looks up parcels all the time, at full speed, so a " +
        "hash-collisions finding is a false positive.",
        "none",
        ArrangeLargeTables);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description => _description;

    public override string Problem { get; }

    public override IReadOnlyDictionary<string, string> ProcessEnvironment => Problem == "none" ? NoVariables : _fewCollections;

    public override IReadOnlyList<string> TrapFor => Problem == "none" ? ["hash-collisions", "high-cpu"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [.. (facts["tables"] as JsonArray ?? []).Select(table => new ExpectedFinding(Problem,
        [
            Subject.Type(table!["keyType"]!.GetValue<string>()),
            Subject.Field(table["field"]!.GetValue<string>()),
            .. table["hashMethod"] is { } method ? [Subject.Method(method.GetValue<string>())] : (Subject[])[],
        ]))];

    public override JsonObject Arrange(ScenarioContext context) => _arrange();

    private static JsonObject ArrangeStructKeys()
    {
        TravelTimes.Load();
        int planner = 0;
        ScenarioContext.StartThread("Route planner", () =>
        {
            planner = Environment.CurrentManagedThreadId;
            TravelTimes.Plan();
        });
        ScenarioContext.WaitUntil(() => TravelTimes.Rounds > 2, "three rounds of planning finished");
        return new JsonObject
        {
            ["tables"] = new JsonArray(new JsonObject
            {
                ["keyType"] = $"{Namespace}.RouteKey",
                ["field"] = $"{Namespace}.TravelTimes._minutes",
                ["keys"] = TravelTimes.Routes,
                ["hashCodes"] = TravelTimes.DepotCount,
                ["thread"] = planner,
                ["lookUp"] = $"{Namespace}.TravelTimes.Minutes",
            }),
        };
    }

    private static JsonObject ArrangeHashMethods()
    {
        RouteMap.Current.Search();
        RouteMap.Current.Locate();
        int tracker = 0;
        ScenarioContext.StartThread("Van tracker", () =>
        {
            tracker = Environment.CurrentManagedThreadId;
            RouteMap.Current.Track();
        });
        ScenarioContext.WaitUntil(() => RouteMap.Current.Rounds > 0, "a round of tracking finished");
        return new JsonObject
        {
            ["tables"] = new JsonArray(
                new JsonObject
                {
                    ["keyType"] = $"{Namespace}.GridCell",
                    ["field"] = $"{Namespace}.RouteMap._visited",
                    ["hashMethod"] = $"{Namespace}.GridCell.GetHashCode",
                    ["keys"] = RouteMap.Side * RouteMap.Side,
                    ["hashCodes"] = 256,
                },
                new JsonObject
                {
                    ["keyType"] = "System.String",
                    ["field"] = $"{Namespace}.RouteMap._vans",
                    ["hashMethod"] = $"{Namespace}.PlateComparer.GetHashCode",
                    ["keys"] = RouteMap.Vans,
                    ["hashCodes"] = 1,
                    ["thread"] = tracker,
                    ["lookUp"] = $"{Namespace}.RouteMap.IsKnown",
                }),
        };
    }

    private static JsonObject ArrangeLargeTables()
    {
        DepotTables tables = DepotTables.Current;
        tables.Load();
        ScenarioContext.StartThread("Parcel sorter", tables.Sort);
        ScenarioContext.WaitUntil(() => tables.Rounds > 10, "ten rounds of sorting finished");
        return new JsonObject
        {
            ["tables"] = new JsonObject
            {
                ["_parcels"] = DepotTables.Keys,
                ["_shifts"] = DepotTables.Keys,
                ["_shelves"] = DepotTables.Keys,
                ["_weights"] = DepotTables.Keys,
                ["_stops"] = DepotTables.Keys / DepotTables.HousesPerStreet * DepotTables.StopsPerStreet,
                ["_vans"] = DepotTables.FewVans,
            },
            ["stopsPerStreet"] = DepotTables.StopsPerStreet,
        };
    }
}
