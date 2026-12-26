// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.DueDates;

/// <summary>An empty <c>DateTime?</c>, whose value some code reads without asking whether there is one.</summary>
public sealed class DueDatesProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.DueDates";

    private Loan _loan;

    public override string Name => "due-dates";

    public override string Title => "A loan without an end has no due date, and the reminder reads the date's value.";

    public override CrashLabel Label { get; } = new(CrashLabel.InvalidOperation, At + ".Reminder.Text", MissingValue.Null,
        ValueSource.Field(At + ".Loan.Due").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Reminder.DayOfWeek", static () => Reminder.DayOfWeek(Endless())),
        new(At + ".Reminder.Cast", static () => Reminder.Cast(Endless())),
        new(At + ".Reminder.IfAny", static () => Reminder.IfAny(Endless())),
        new(At + ".Reminder.OrNever", static () => Reminder.OrNever(Endless())),
        new(At + ".Reminder.OrDefault", static () => Reminder.OrDefault(Endless())),
        new(At + ".Reminder.IsLate", static () => Reminder.IsLate(Endless(), new DateTime(2026, 5, 1))),
        new(At + ".Reminder.Pattern", static () => Reminder.Pattern(Endless())),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Desk.Lend", static () => Desk.Lend("Dune", 14).Due),
        new(At + ".Desk.Forgive", static () => { Loan loan = Desk.Lend("Dune", 14); Desk.Forgive(loan); return loan.Due; }),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Desk.Lend", static () => Desk.Lend("Dune", 14).Due),
        new(At + ".Desk.Give", static () => Desk.Give("Emma").Due),
    ];

    public override void Arrange() => _loan = Endless();

    public override void Repair() => _loan.Due = new DateTime(2026, 5, 1);

    public override void RepairDecoys() => _loan.Returned = new DateTime(2026, 4, 1);

    public override void Run() => Reminder.Text(_loan);

    private static Loan Endless() => Desk.Give("Emma");
}

public sealed class Loan
{
    public string Title { get; init; }

    public DateTime? Due { get; set; }

    public DateTime? Returned { get; set; }
}

public static class Desk
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Loan Lend(string title, int days) => new() { Title = title, Due = new DateTime(2026, 4, 1).AddDays(days) };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Loan Give(string title) => new() { Title = title };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Forgive(Loan loan) => loan.Due = null;
}

public static class Reminder
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Text(Loan loan) => loan.Title + " is due in " + loan.Due.Value.Year;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static DayOfWeek DayOfWeek(Loan loan) => loan.Due.Value.DayOfWeek;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static DateTime Cast(Loan loan) => (DateTime)loan.Due;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int IfAny(Loan loan) => loan.Due.HasValue ? loan.Due.Value.Day : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static DateTime OrNever(Loan loan) => loan.Due ?? DateTime.MaxValue;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static DateTime OrDefault(Loan loan) => loan.Due.GetValueOrDefault();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsLate(Loan loan, DateTime today) => loan.Due < today;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Pattern(Loan loan) => loan.Due is { } due ? due.Month : 0;
}
