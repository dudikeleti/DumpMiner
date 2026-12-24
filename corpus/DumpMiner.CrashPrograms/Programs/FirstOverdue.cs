// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Reminders;

/// <summary><c>FirstOrDefault</c> found nothing.</summary>
public sealed class FirstOverdueProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Reminders.ReminderDesk.NextToCall";

    private readonly List<Bill> _bills = [];

    public override string Name => "first-overdue";

    public override string Title => "No bill is overdue, and the desk asks for the debtor of the first one that is.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, Method, MissingValue.Null,
        ValueSource.Return("System.Linq.Enumerable.FirstOrDefault").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 30; i++)
        {
            _bills.Add(new Bill { Debtor = "Debtor " + i, DaysOpen = i });
        }
    }

    public override void Repair() => _bills[29].DaysOpen = 90;

    public override void Run() => ReminderDesk.NextToCall(_bills);
}

public sealed class Bill
{
    public string Debtor { get; set; }

    public int DaysOpen { get; set; }
}

public static class ReminderDesk
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string NextToCall(List<Bill> bills) => "Call " + bills.FirstOrDefault(static b => b.DaysOpen > 60).Debtor;
}
