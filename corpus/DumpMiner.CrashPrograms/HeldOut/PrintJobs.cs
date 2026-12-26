// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.PrintJobs;

/// <summary>A field that code reads around loops, <c>try</c> blocks and early returns.</summary>
public sealed class PrintJobsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.PrintJobs";

    private Printer _printer;

    public override string Name => "print-jobs";

    public override string Title => "The paper was taken out of the printer, and the next page asks the paper for its size.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Printer.Page", MissingValue.Null,
        ValueSource.Field(At + ".Printer.Paper").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Jobs.Drain", static () => Jobs.Drain(Empty())),
        new(At + ".Jobs.Fits", static () => Jobs.Fits(Empty(), 5)),
        new(At + ".Jobs.Quietly", static () => Jobs.Quietly(Empty())),
        new(At + ".Jobs.Always", static () => Jobs.Always(Empty())),
        new(At + ".Jobs.Logged", static () => Jobs.Logged(Empty())),
        new(At + ".Jobs.Grid", static () => Jobs.Grid(Empty(), 2, 2), static () => Jobs.Grid(Empty(), 0, 0)),
        new(At + ".Jobs.Refuse", static () => Jobs.Refuse(Empty(), 0), static () => Jobs.Refuse(Empty(), 3)),
        new(At + ".Jobs.Either", static () => Jobs.Either(Empty(), true), static () => Jobs.Either(Empty(), false)),
        new(At + ".Jobs.Late", static () => Jobs.Late(Empty(), 1), static () => Jobs.Late(Empty(), 30)),
        new(At + ".Jobs.WaitFor", static () => Jobs.WaitFor(Empty(), 3)),
        new(At + ".Jobs.Named", static () => Jobs.Named(Empty(), "wide"), static () => Jobs.Named(Empty(), "long"), static () => Jobs.Named(Empty(), "")),
        new(At + ".Jobs.Sorted", static () => Jobs.Sorted(Empty(), Office.Ready()), static () => Jobs.Sorted(Office.Ready(), Empty())),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Office.Ready", static () => Office.Ready().Paper),
        new(At + ".Printer.TakeOut", static () => Empty().Paper),
    ];

    public override IReadOnlyList<MemberChange> Makes => [new(At + ".Office.Ready", static () => Office.Ready().Paper)];

    public override void Arrange() => _printer = Empty();

    public override void Repair() => _printer.Paper = new Paper();

    public override void Run() => _printer.Page(1);

    private static Printer Empty()
    {
        Printer printer = Office.Ready();
        printer.TakeOut();
        return printer;
    }
}

public sealed class Paper
{
    public int Width = 21;

    public int Height = 30;

    public int Sheets = 3;
}

public sealed class Printer
{
    public Paper Paper;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Page(int number) => number * Paper.Height;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void TakeOut() => Paper = null;
}

public static class Office
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Printer Ready() => new() { Paper = new Paper() };
}

public static class Jobs
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Drain(Printer printer)
    {
        int pages = 0;
        do
        {
            pages++;
        }
        while (printer.Paper.Sheets > pages);

        return pages;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Fits(Printer printer, int width)
    {
        bool any = printer.Paper != null;
        if (!any)
        {
            return false;
        }

        return printer.Paper.Width >= width;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Quietly(Printer printer)
    {
        try
        {
            return printer.Paper.Sheets;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Always(Printer printer)
    {
        int pages = 0;
        try
        {
            pages = 2;
        }
        finally
        {
            if (printer.Paper != null)
            {
                printer.Paper.Sheets -= pages;
            }
        }

        return pages;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Logged(Printer printer)
    {
        using StringWriter log = new();
        log.Write("page ");
        log.Write(printer.Paper.Width);
        return log.ToString();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Grid(Printer printer, int rows, int columns)
    {
        Paper paper = printer.Paper;
        int area = 0;
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                if ((row + column) % 2 == 1)
                {
                    area += paper.Width * paper.Height;
                }
            }
        }

        return area;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Refuse(Printer printer, int copies)
    {
        if (copies == 0 || printer.Paper == null)
        {
            return 0;
        }

        return copies * printer.Paper.Sheets;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Either(Printer printer, bool wide)
    {
        if (wide || printer.Paper != null)
        {
            return printer.Paper.Width;
        }

        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Late(Printer printer, int pages)
    {
        int height = printer.Paper?.Height ?? 0;
        if (pages > 20)
        {
            height += printer.Paper.Height;
        }

        return height;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int WaitFor(Printer printer, int times)
    {
        while (printer.Paper == null)
        {
            if (times-- == 0)
            {
                return 0;
            }
        }

        return printer.Paper.Sheets;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Named(Printer printer, string side) => side switch
    {
        "wide" when printer.Paper != null => printer.Paper.Width,
        "long" => printer.Paper?.Height ?? 0,
        _ => 0,
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Sorted(Printer first, Printer second)
    {
        if (first.Paper == null || second.Paper == null)
        {
            return first.Paper == second.Paper ? 0 : 1;
        }

        return first.Paper.Width.CompareTo(second.Paper.Width);
    }
}
