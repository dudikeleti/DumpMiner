// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.MeterScales;

/// <summary>A number that is zero, which code divides by after checks of several kinds.</summary>
public sealed class MeterScalesProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.MeterScales";

    private Meter _meter;

    public override string Name => "meter-scales";

    public override string Title => "A meter was never calibrated, and a reading is divided by its scale.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.DivideByZero, At + ".Readings.Units", MissingValue.Zero,
        ValueSource.Field(At + ".Meter.Scale").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Readings.Remainder", static () => Readings.Remainder(500, Raw())),
        new(At + ".Readings.IfCalibrated", static () => Readings.IfCalibrated(500, Raw())),
        new(At + ".Readings.InRange", static () => Readings.InRange(500, Raw())),
        new(At + ".Readings.UntilCalibrated", static () => Readings.UntilCalibrated(500, Raw())),
        new(At + ".Readings.All", static () => Readings.All([500, 600], Raw())),
        new(At + ".Readings.Difference", static () => Readings.Difference(500, Raw())),
        new(At + ".Readings.NotOne", static () => Readings.NotOne(500, Raw())),
        new(At + ".Meter.Text", static () => Raw().Text()),
        new(At + ".Workshop.Calibrate", static () => Workshop.Calibrate(Raw(), 2)),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Workshop.Calibrate", static () => { Meter meter = Raw(); Workshop.Calibrate(meter, 3); return (int)meter.Scale; }),
        new(At + ".Readings.UntilCalibrated", static () => { Meter meter = Raw(); Readings.UntilCalibrated(500, meter); return (int)meter.Scale; }),
    ];

    public override IReadOnlyList<MemberChange> Makes => [new(At + ".Workshop.Build", static () => (int)Workshop.Build("M1").Scale)];

    public override void Arrange() => _meter = Raw();

    public override void Repair() => _meter.Scale = 10;

    public override void RepairDecoys() => _meter.Offset = 5;

    public override void Run() => Readings.Units(500, _meter);

    private static Meter Raw() => Workshop.Build("M1");
}

public sealed class Meter
{
    public string Serial { get; init; }

    public long Scale { get; set; }

    public long Offset { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Text() => Serial + " 1:" + Scale;
}

public static class Workshop
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Meter Build(string serial) => new() { Serial = serial };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Calibrate(Meter meter, int steps)
    {
        for (int i = 0; i < steps; i++)
        {
            meter.Scale += 5;
        }
    }
}

public static class Readings
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Units(long reading, Meter meter) => (reading - meter.Offset) / meter.Scale;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Remainder(long reading, Meter meter) => reading % meter.Scale == 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long IfCalibrated(long reading, Meter meter)
    {
        long scale = meter.Scale;
        if (scale is 0)
        {
            return reading;
        }

        return reading / scale;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long InRange(long reading, Meter meter) => meter.Scale is > 0 and < 100 ? reading / meter.Scale : -1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long UntilCalibrated(long reading, Meter meter)
    {
        while (meter.Scale == 0)
        {
            meter.Scale++;
        }

        return reading / meter.Scale;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long All(long[] readings, Meter meter)
    {
        long sum = 0;
        foreach (long reading in readings)
        {
            sum += reading / meter.Scale;
        }

        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Difference(long reading, Meter meter) => reading - meter.Scale;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long NotOne(long reading, Meter meter) => meter.Scale != 1 ? reading / meter.Scale : reading;
}
