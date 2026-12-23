// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.WaterBills;

/// <summary>A number that may be missing, that some code asks for and some takes as it is.</summary>
public sealed class WaterBillsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.WaterBills";

    private Meter _meter;

    public override string Name => "water-bills";

    public override string Title => "A meter was not read this year, and the bill takes the value of the reading.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.InvalidOperation, At + ".Bills.Total", MissingValue.Null,
        ValueSource.Field(At + ".Meter.Reading").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Bills.Whole", static () => Bills.Whole(Unread())),
        new(At + ".Bills.Estimate", static () => Bills.Estimate(Unread())),
        new(At + ".Bills.Text", static () => Bills.Text(Unread())),
        new(At + ".Bills.Sum", static () => Bills.Sum([Meters.Install(), Unread()])),
        new(At + ".Bills.SumOfRead", static () => Bills.SumOfRead([Meters.Install(), Unread()])),
        new(At + ".Bills.IsHigh", static () => Bills.IsHigh(Unread())),
        new(At + ".Bills.Rounded", static () => Bills.Rounded(Unread())),
        new(At + ".Bills.Growth", static () => Bills.Growth(Unread(), Meters.Install()), static () => Bills.Growth(Meters.Install(), Unread())),
        new(At + ".Bills.OrThrow", static () => Refused(static () => Bills.OrThrow(Unread()))),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Meters.Install", static () => Meters.Install().Reading),
        new(At + ".Meters.NewYear", static () => Unread().Reading),
        new(At + ".Meters.Read", static () => { Meter meter = Unread(); Meters.Read(meter, 7.5m); return meter.Reading; }),
    ];

    public override IReadOnlyList<MemberChange> Makes => [new(At + ".Meters.Install", static () => Meters.Install().Reading)];

    public override void Arrange() => _meter = Unread();

    public override void Repair() => _meter.Reading = 12.5m;

    public override void Run() => Bills.Total(_meter);

    private static Meter Unread()
    {
        Meter meter = Meters.Install();
        Meters.NewYear(meter);
        return meter;
    }

    private static void Refused(Action run)
    {
        try
        {
            run();
        }
        catch (ArgumentException)
        {
        }
    }
}

public sealed class Meter
{
    public decimal? Reading;
}

public static class Meters
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Meter Install() => new() { Reading = 1.5m };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void NewYear(Meter meter) => meter.Reading = null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Read(Meter meter, decimal value) => meter.Reading = value;
}

public static class Bills
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal Total(Meter meter) => 2 * meter.Reading.Value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Whole(Meter meter)
    {
        decimal? reading = meter.Reading;
        return (int)reading.Value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal Estimate(Meter meter) => meter.Reading ?? 10;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Text(Meter meter) => "Read: " + meter.Reading.ToString();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal Sum(Meter[] meters)
    {
        decimal sum = 0;
        foreach (Meter meter in meters)
        {
            sum += meter.Reading.Value;
        }

        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal SumOfRead(Meter[] meters)
    {
        decimal sum = 0;
        foreach (Meter meter in meters)
        {
            if (meter.Reading.HasValue)
            {
                sum += meter.Reading.Value;
            }
        }

        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsHigh(Meter meter) => meter.Reading > 100;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal Rounded(Meter meter) => meter.Reading is { } reading ? Math.Round(reading) : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal Growth(Meter before, Meter after) => before.Reading is null ? 0 : after.Reading.Value - before.Reading.Value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal OrThrow(Meter meter)
    {
        if (!meter.Reading.HasValue)
        {
            throw new ArgumentException("The meter was not read.", nameof(meter));
        }

        return meter.Reading.Value;
    }
}
