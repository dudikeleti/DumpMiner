// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Zones;

/// <summary>The divisor is what a method returned.</summary>
public sealed class ParcelZoneProgram : CrashProgram
{
    private readonly List<Zone> _zones = [];

    public override string Name => "parcel-zone";

    public override string Title => "A zone's price steps were not loaded, and a parcel's weight is divided by the size of a step.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.DivideByZero, "DumpMiner.CrashPrograms.Zones.ZonePrices.Steps", MissingValue.Zero,
        ValueSource.Local("step", "DumpMiner.CrashPrograms.Zones.ZonePrices.Steps"),
        ValueSource.Return("DumpMiner.CrashPrograms.Zones.Zone.StepSize").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 12; i++)
        {
            _zones.Add(new Zone { Name = "Zone " + i, Limits = i == 8 ? [] : [500 * (i + 1), 1_000 * (i + 1)] });
        }
    }

    public override void Repair() => _zones[8].Limits = _zones[0].Limits;

    public override void RepairDecoys() => _zones[8].Surcharge = 2;

    public override void Run()
    {
        foreach (Zone zone in _zones)
        {
            ZonePrices.Steps(zone, 1_900);
        }
    }
}

public sealed class Zone
{
    public string Name;
    public int Surcharge;
    public int[] Limits;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int StepSize()
    {
        int smallest = 0;
        foreach (int limit in Limits)
        {
            smallest = smallest == 0 ? limit : Math.Min(smallest, limit);
        }

        return smallest;
    }
}

public static class ZonePrices
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Steps(Zone zone, int grams)
    {
        int step = zone.StepSize();
        return zone.Surcharge + (grams / step);
    }
}
