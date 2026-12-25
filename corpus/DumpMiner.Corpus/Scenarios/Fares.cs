// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Fares;

/// <summary>From where to where. Two that say the same are not equal, which is the defect when one is a key.</summary>
internal sealed class Route(string from, string to)
{
    public string From { get; } = from;

    public string To { get; } = to;
}

/// <summary>From where to where. Two that say the same are equal.</summary>
internal sealed record Line(string From, string To);

/// <summary>A traveller, whom the station knows for as long as the visit lasts.</summary>
internal sealed class Visitor(int number)
{
    public static readonly List<Visitor> Present = [];

    public int Number { get; } = number;
}

/// <summary>What the station has worked out before, so as not to do so again.</summary>
internal static class Remembered
{
    public const int ScheduleSize = 8 * 1024;

    public static readonly Dictionary<Route, byte[]> Schedules = [];

    public static readonly Dictionary<Visitor, byte[]> Itineraries = [];

    public static readonly Dictionary<Line, byte[]> Timetables = [];

    public static byte[] ScheduleOf(string from, string to)
    {
        var route = new Route(from, to);
        if (!Schedules.TryGetValue(route, out byte[]? schedule))
        {
            Schedules.Add(route, schedule = new byte[ScheduleSize]);
        }

        return schedule;
    }

    public static byte[] ItineraryOf(Visitor visitor)
    {
        if (!Itineraries.TryGetValue(visitor, out byte[]? itinerary))
        {
            Itineraries.Add(visitor, itinerary = new byte[ScheduleSize]);
        }

        return itinerary;
    }

    public static byte[] TimetableOf(string from, string to)
    {
        var line = new Line(from, to);
        if (!Timetables.TryGetValue(line, out byte[]? timetable))
        {
            Timetables.Add(line, timetable = new byte[ScheduleSize]);
        }

        return timetable;
    }
}
