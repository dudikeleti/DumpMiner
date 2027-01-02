// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.RoutePlanning;

/// <summary>A route between two zones, as one of the depots drives it.</summary>
// The defect: a struct that holds a reference and has no GetHashCode of its own is hashed by its first field alone, and
// there are only a few depots.
internal readonly struct RouteKey(string depot, int from, int to)
{
    public readonly string Depot = depot;
    public readonly int From = from;
    public readonly int To = to;
}

/// <summary>How long each route takes.</summary>
internal static class TravelTimes
{
    public const int Zones = 45;

    private static readonly string[] Depots = ["Breda", "Venlo", "Zwolle", "Tilburg"];
    private static readonly Dictionary<RouteKey, int> _minutes = [];
    private static int _rounds;

    /// <summary>The rounds of planning that finished.</summary>
    public static int Rounds => Volatile.Read(ref _rounds);

    public static int Routes => _minutes.Count;

    public static int DepotCount => Depots.Length;

    public static void Load()
    {
        foreach (RouteKey route in All())
        {
            _minutes[route] = 10 + Math.Abs(route.From - route.To);
        }
    }

    /// <summary>Plans again and again: each round looks up every route.</summary>
    public static void Plan()
    {
        long total = 0;
        while (total >= 0)
        {
            foreach (RouteKey route in All())
            {
                total += Minutes(route);
            }

            total %= int.MaxValue;
            Interlocked.Increment(ref _rounds);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Minutes(RouteKey route) => _minutes.TryGetValue(route, out int minutes) ? minutes : 0;

    private static IEnumerable<RouteKey> All() =>
        from depot in Depots
        from start in Enumerable.Range(0, Zones)
        from end in Enumerable.Range(0, Zones)
        select new RouteKey(depot, start, end);
}

/// <summary>A cell of the map's grid.</summary>
internal readonly struct GridCell(int x, int y) : IEquatable<GridCell>
{
    public int X { get; } = x;

    public int Y { get; } = y;

    public bool Equals(GridCell other) => X == other.X && Y == other.Y;

    public override bool Equals(object? obj) => obj is GridCell other && Equals(other);

    // The defect: the cells of a grid of 200 by 200 have only 256 different values of X ^ Y.
    public override int GetHashCode() => X ^ Y;
}

/// <summary>License plates, which people write with and without dashes, in letters of either case.</summary>
internal sealed class PlateComparer : IEqualityComparer<string>
{
    public bool Equals(string? x, string? y) => Normalized(x) == Normalized(y);

    // The defect: every plate is as long as the others.
    public int GetHashCode(string obj) => Normalized(obj)!.Length;

    private static string? Normalized(string? plate) => plate?.Replace("-", "", StringComparison.Ordinal).ToUpperInvariant();
}

/// <summary>Which cells a search of the map has visited, and where each van is.</summary>
internal sealed class RouteMap
{
    public const int Side = 200;
    public const int Vans = 1_500;

    public static RouteMap Current { get; } = new();

    private readonly HashSet<GridCell> _visited = [];
    private readonly ConcurrentDictionary<string, GridCell> _vans = new(new PlateComparer());
    private int _rounds;

    /// <summary>The rounds of tracking that finished.</summary>
    public int Rounds => Volatile.Read(ref _rounds);

    public void Search()
    {
        for (int x = 0; x < Side; x++)
        {
            for (int y = 0; y < Side; y++)
            {
                _visited.Add(new GridCell(x, y));
            }
        }
    }

    public void Locate()
    {
        for (int van = 0; van < Vans; van++)
        {
            _vans[PlateOf(van)] = new GridCell(van % Side, van / Side);
        }
    }

    /// <summary>Follows the vans again and again: each round looks up every van.</summary>
    public void Track()
    {
        string[] plates = [.. Enumerable.Range(0, Vans).Select(PlateOf)];
        while (plates.All(IsKnown))
        {
            Interlocked.Increment(ref _rounds);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool IsKnown(string plate) => _vans.TryGetValue(plate, out _);

    private static string PlateOf(int van) => string.Create(CultureInfo.InvariantCulture, $"NL-{van:D4}-V");
}

/// <summary>A parcel's place in the network: a record compares and hashes all of its parts.</summary>
internal readonly record struct ParcelKey(string Depot, int Zone, int Number);

/// <summary>A driver's shift, hashed by its first field alone, which differs from shift to shift.</summary>
internal readonly struct ShiftKey(string id, string depot)
{
    public readonly string Id = id;
    public readonly string Depot = depot;
}

/// <summary>A place on a shelf: a struct without references or gaps is hashed by all of its bytes.</summary>
internal readonly struct ShelfKey(int aisle, int shelf)
{
    public readonly int Aisle = aisle;
    public readonly int Shelf = shelf;
}

/// <summary>A stop, hashed by its street alone: the houses of a street share a hash code.</summary>
internal readonly struct StopKey(int street, int house) : IEquatable<StopKey>
{
    public int Street { get; } = street;

    public int House { get; } = house;

    public bool Equals(StopKey other) => Street == other.Street && House == other.House;

    public override bool Equals(object? obj) => obj is StopKey other && Equals(other);

    public override int GetHashCode() => Street;
}

/// <summary>The tables a depot works with all day.</summary>
internal sealed class DepotTables
{
    public const int Keys = 20_000;
    public const int HousesPerStreet = 20;
    public const int StopsPerStreet = 18;
    public const int FewVans = 300;

    public static DepotTables Current { get; } = new();

    private readonly Dictionary<ParcelKey, int> _parcels = [];
    private readonly Dictionary<ShiftKey, int> _shifts = [];
    private readonly HashSet<ShelfKey> _shelves = [];
    private readonly HashSet<StopKey> _stops = [];
    private readonly ConcurrentDictionary<string, int> _weights = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _vans = new(new PlateComparer());
    private int _rounds;

    /// <summary>The rounds of sorting that finished.</summary>
    public int Rounds => Volatile.Read(ref _rounds);

    public void Load()
    {
        for (int i = 0; i < Keys; i++)
        {
            string id = i.ToString("D5", CultureInfo.InvariantCulture);
            _parcels[new ParcelKey("Breda", i % 40, i)] = i;
            _shifts[new ShiftKey(id, "Breda")] = i;
            _shelves.Add(new ShelfKey(i / 100, i % 100));
            _stops.Add(new StopKey(i / HousesPerStreet, i % HousesPerStreet));
            _weights[id] = i;
        }

        // Two houses of each street are done, which leaves free places in the set.
        _stops.RemoveWhere(static stop => stop.House >= StopsPerStreet);

        for (int van = 0; van < FewVans; van++)
        {
            _vans[van.ToString("D4", CultureInfo.InvariantCulture)] = van;
        }
    }

    /// <summary>Sorts parcels again and again: each round looks up every parcel.</summary>
    public void Sort()
    {
        long total = 0;
        while (total >= 0)
        {
            for (int i = 0; i < Keys; i++)
            {
                total += Shelf(new ParcelKey("Breda", i % 40, i));
            }

            total %= int.MaxValue;
            Interlocked.Increment(ref _rounds);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int Shelf(ParcelKey parcel) => _parcels.GetValueOrDefault(parcel);
}
