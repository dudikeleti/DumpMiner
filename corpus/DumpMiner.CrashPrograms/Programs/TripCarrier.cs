// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Trips;

/// <summary>The null field is inside a struct that is a field of the object.</summary>
public sealed class TripCarrierProgram : CrashProgram
{
    private readonly List<Trip> _trips = [];

    public override string Name => "trip-carrier";

    public override string Title => "The way back of a trip has no carrier yet, and the summary prints the codes of both.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Trips.TripSummary.Codes", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Trips.Leg.Carrier").AsKey());

    public override void Arrange()
    {
        var carrier = new Carrier { Code = "KL", Country = "NL" };
        for (int i = 0; i < 25; i++)
        {
            _trips.Add(new Trip { Id = i, Outbound = new Leg { From = "AMS", To = "OSL", Carrier = carrier }, Return = new Leg { From = "OSL", To = "AMS", Carrier = i == 9 ? null : carrier } });
        }
    }

    public override void Repair() => _trips[9].Return.Carrier = _trips[0].Return.Carrier;

    public override void RepairDecoys() => _trips[9].Return.Gate = "B4";

    public override void Run()
    {
        foreach (Trip trip in _trips)
        {
            TripSummary.Codes(trip);
        }
    }
}

public sealed class Carrier
{
    public string Code;
    public string Country;
}

public struct Leg
{
    public string From;
    public string To;
    public string Gate;
    public Carrier Carrier;
}

public sealed class Trip
{
    public int Id;
    public Leg Outbound;
    public Leg Return;
}

public static class TripSummary
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Codes(Trip trip) => trip.Outbound.Carrier.Code + "/" + trip.Return.Carrier.Code;
}
