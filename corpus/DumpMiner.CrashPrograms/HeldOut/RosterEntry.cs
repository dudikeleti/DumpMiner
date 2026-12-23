// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Rosters;

/// <summary>An element of a <c>List</c> is null, reached through the list's indexer.</summary>
public sealed class RosterEntryProgram : CrashProgram
{
    private readonly Roster _roster = new();

    public override string Name => "roster-entry";

    public override string Title => "Nobody was planned on the fourth day, and the roster prints everybody's name.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Rosters.Roster.Line", MissingValue.Null,
        ValueSource.Element("DumpMiner.CrashPrograms.Rosters.Roster.Days[3]").Or(ValueSource.Return("System.Collections.Generic.List<T>.get_Item")).AsKey());

    public override void Arrange()
    {
        for (int day = 0; day < 7; day++)
        {
            _roster.Days.Add(day == 3 ? null : new Shift { Nurse = "Nurse " + day });
        }
    }

    public override void Repair() => _roster.Days[3] = _roster.Days[0];

    public override void RepairDecoys() => _roster.Title = "Week 52";

    public override void Run()
    {
        for (int day = 0; day < _roster.Days.Count; day++)
        {
            _roster.Line(day);
        }
    }
}

public sealed class Shift
{
    public string Nurse { get; set; }
}

public sealed class Roster
{
    public string Title { get; set; }

    public List<Shift> Days { get; } = [];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Line(int day) => day + ": " + Days[day].Nurse + Title;
}
