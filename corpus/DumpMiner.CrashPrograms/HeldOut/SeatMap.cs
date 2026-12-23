// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Seats;

/// <summary>A row of a jagged array is null.</summary>
public sealed class SeatMapProgram : CrashProgram
{
    private Hall _hall;

    public override string Name => "seat-map";

    public override string Title => "The hall has no row three, and a seat in it is priced.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Seats.Hall.PriceOf", MissingValue.Null,
        ValueSource.Element("DumpMiner.CrashPrograms.Seats.Hall._rows[3]").AsKey());

    public override void Arrange() => _hall = new Hall(rows: 6, seats: 10, skipped: 3);

    public override void Repair() => _hall.AddRow(3, 10);

    public override void RepairDecoys() => _hall.Balcony = [[]];

    public override void Run()
    {
        _hall.PriceOf(2, 4);
        _hall.PriceOf(3, 4);
    }
}

public sealed class Seat
{
    public int Number;
    public decimal Price;
}

public sealed class Hall
{
    private readonly Seat[][] _rows;

    public Hall(int rows, int seats, int skipped)
    {
        _rows = new Seat[rows][];
        for (int row = 0; row < rows; row++)
        {
            if (row != skipped)
            {
                AddRow(row, seats);
            }
        }
    }

    public Seat[][] Balcony { get; set; }

    public void AddRow(int row, int seats) => _rows[row] = [.. Enumerable.Range(0, seats).Select(i => new Seat { Number = i, Price = 20 + row })];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public decimal PriceOf(int row, int seat) => _rows[row][seat].Price + (Balcony is null ? 0 : 1);
}
