// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.ShiftPlans;

/// <summary>An empty number that code reads through an interface, in place and as part of a formula.</summary>
public sealed class ShiftPlansProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.ShiftPlans";

    private Shift _shift;

    public override string Name => "shift-plans";

    public override string Title => "A shift has not ended yet, and the payslip reads the value of its end.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.InvalidOperation, At + ".Payslip.Hours", MissingValue.Null,
        ValueSource.Field(At + ".Shift.End").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Payslip.Pay", static () => Payslip.Pay(Planner.Start(9))),
        new(At + ".Payslip.HoursSoFar", static () => Payslip.HoursSoFar(Planner.Start(9), 12)),
        new(At + ".Payslip.HoursIfOver", static () => Payslip.HoursIfOver(Planner.Start(9))),
        new(At + ".Payslip.IsLong", static () => Payslip.IsLong(Planner.Start(9))),
        new(At + ".Payslip.Text", static () => Payslip.Text(Planner.Start(9))),
        new(At + ".Payslip.Overlap", static () => Payslip.Overlap(Planner.Start(9), Planner.Whole(8, 12))),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Planner.Whole", static () => Planner.Whole(9, 17).End),
        new(At + ".Planner.Reopen", static () => { Shift shift = Planner.Whole(9, 17); Planner.Reopen(shift); return shift.End; }),
        new(At + ".Planner.Stop", static () => { Shift shift = Planner.Start(9); Planner.Stop(shift, 17); return shift.End; }),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Planner.Start", static () => Planner.Start(9).End),
        new(At + ".Planner.Whole", static () => Planner.Whole(9, 17).End),
    ];

    public override void Arrange() => _shift = Planner.Start(9);

    public override void Repair() => _shift.End = 17;

    public override void RepairDecoys() => _shift.Break = 1;

    public override void Run() => Payslip.Hours(_shift);
}

public interface IShift
{
    int Begin { get; }

    int? End { get; }
}

public sealed class Shift : IShift
{
    public int Begin { get; init; }

    public int? Break { get; set; }

    public int? End { get; set; }
}

public static class Planner
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Shift Start(int hour) => new() { Begin = hour };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Shift Whole(int begin, int end) => new() { Begin = begin, End = end };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Stop(Shift shift, int hour)
    {
        if (hour > shift.Begin)
        {
            shift.End = hour;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Reopen(Shift shift) => shift.End = null;
}

public static class Payslip
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Hours(Shift shift) => shift.End.Value - shift.Begin - (shift.Break ?? 0);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Pay(IShift shift) => (shift.End.Value - shift.Begin) * 20;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int HoursSoFar(IShift shift, int now) => (shift.End ?? now) - shift.Begin;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int HoursIfOver(Shift shift)
    {
        if (!shift.End.HasValue)
        {
            return 0;
        }

        return shift.End.Value - shift.Begin;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsLong(Shift shift) => shift.End - shift.Begin > 8;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Text(Shift shift) => shift.Begin + " to " + shift.End;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Overlap(Shift left, Shift right) => right.End != null && left.End.Value > right.Begin;
}
