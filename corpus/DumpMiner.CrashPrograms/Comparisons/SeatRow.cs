// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Halls;

/// <summary>The value is missing from an element of an array.</summary>
public sealed class SeatRowProgram : ComparedProgram
{
    private readonly Hall _hall = new();

    public override string Name => "seat-row";

    public override string Title => "Four of the 64 seats of a hall have nobody in them, and one is asked for the guest's name.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Halls.Usher.NameAt", MissingValue.Null,
        ValueSource.Element("DumpMiner.CrashPrograms.Halls.Hall.Seats[40]").AsKey());

    public override IReadOnlyList<object> Objects => _hall.Seats;

    public override void Arrange()
    {
        for (int i = 0; i < _hall.Seats.Length; i++)
        {
            _hall.Seats[i] = i is 7 or 8 or 40 or 61 ? null : new Guest { Name = $"Guest {i}" };
        }
    }

    public override void Repair() => _hall.Seats[40] = _hall.Seats[0];

    public override void Run() => Usher.NameAt(_hall, 40);
}

public sealed class Guest
{
    public string Name { get; init; }
}

public sealed class Hall
{
    public Guest[] Seats { get; } = new Guest[64];
}

public static class Usher
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string NameAt(Hall hall, int seat) => hall.Seats[seat].Name;
}
