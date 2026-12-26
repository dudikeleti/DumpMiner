// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.RouteLegs;

/// <summary>A field of a struct that other objects and arrays hold, used in place, through a copy and through a reference.</summary>
public sealed class RouteLegsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.RouteLegs";

    private Route _route;

    public override string Name => "route-legs";

    public override string Title => "The first leg of a route has no stop yet, and the summary reads the stop's town.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Printer.Summary", MissingValue.Null,
        ValueSource.Field(At + ".Leg.Stop").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Printer.Last", static () => Printer.Last(new Route { Legs = [new Leg { Minutes = 5 }] })),
        new(At + ".Printer.ByReference", static () => { Leg leg = default; Printer.ByReference(ref leg); }),
        new(At + ".Printer.ByValue", static () => Printer.ByValue(default)),
        new(At + ".Printer.ByValueChecked", static () => Printer.ByValueChecked(default)),
        new(At + ".Printer.InPlaceChecked", static () => Printer.InPlaceChecked(new Route())),
        new(At + ".Printer.OtherLegChecked", static () => Printer.OtherLegChecked(new Route { Second = new Leg { Stop = new Stop() } })),
        new(At + ".Leg.Describe", static () => default(Leg).Describe()),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Planner.Arrive", static () => { Route route = new(); Planner.Arrive(route, new Stop()); return route.First.Stop; }),
        new(At + ".Planner.Swap", static () => { Leg leg = new() { Stop = new Stop() }; Planner.Swap(ref leg, null); return leg.Stop; }),
    ];

    public override void Arrange() => _route = new Route { Name = "North" };

    public override void Repair() => _route.First.Stop = new Stop();

    public override void RepairDecoys() => _route.Second.Stop = new Stop();

    public override void Run() => Printer.Summary(_route);
}

public sealed class Stop
{
    public string Town = "Leiden";
}

public struct Leg
{
    public Stop Stop;

    public int Minutes;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public readonly string Describe() => Stop.Town + Minutes;
}

public sealed class Route
{
    public string Name;

    public Leg First;

    public Leg Second;

    public Leg[] Legs;
}

public static class Planner
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Arrive(Route route, Stop stop) => route.First.Stop = stop;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Stop Swap(ref Leg leg, Stop stop) => Interlocked.Exchange(ref leg.Stop, stop);
}

public static class Printer
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Summary(Route route) => route.Name + " via " + route.First.Stop.Town;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Last(Route route) => route.Legs[^1].Stop.Town;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ByReference(ref Leg leg) => leg.Stop.Town;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ByValue(Leg leg) => leg.Minutes + leg.Stop.Town;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ByValueChecked(Leg leg) => leg.Stop == null ? "" : leg.Stop.Town;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string InPlaceChecked(Route route) => route.First.Stop != null ? route.First.Stop.Town : route.Name;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string OtherLegChecked(Route route) => route.Second.Stop != null ? route.First.Stop.Town : route.Name;
}
