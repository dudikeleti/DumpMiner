// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.MenuRows;

/// <summary>A text that is parsed: the framework's method refuses the null.</summary>
public sealed class MenuRowsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.MenuRows";

    private Row _row;

    public override string Name => "menu-rows";

    public override string Title => "A row of the menu has no price, and the bill parses the price's text.";

    public override CrashLabel Label { get; } = new(CrashLabel.ArgumentNull, At + ".Bill.Add", MissingValue.Null,
        ValueSource.Argument("s", "System.Int32.Parse"),
        ValueSource.Field(At + ".Row.Price").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Bill.Twice", static () => Bill.Twice(Bare())),
        new(At + ".Bill.IfPriced", static () => Bill.IfPriced(Bare())),
        new(At + ".Bill.OrFree", static () => Bill.OrFree(Bare())),
        new(At + ".Bill.Tried", static () => Bill.Tried(Bare())),
        new(At + ".Bill.Printed", static () => Bill.Printed(Bare())),
        new(At + ".Bill.NameChecked", static () => Bill.NameChecked(Bare())),
        new(At + ".Bill.Digits", static () => Bill.Digits(Bare())),
    ];

    public override IReadOnlyList<MemberChange> Sets => [new(At + ".Menu.Parse", static () => Menu.Parse("Soup;5").Price)];

    public override IReadOnlyList<MemberChange> Makes => [new(At + ".Menu.Parse", static () => Menu.Parse("Soup;5").Price)];

    public override void Arrange() => _row = Bare();

    public override void Repair() => _row.Price = "5";

    public override void RepairDecoys() => _row.Note = "Hot";

    public override void Run() => Bill.Add(_row, 10);

    private static Row Bare() => Menu.Parse("Soup");
}

public sealed class Row
{
    public string Name;

    public string Price;

    public string Note;
}

public static class Menu
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Row Parse(string line)
    {
        string[] cells = line.Split(';');
        var row = new Row { Name = cells[0] };
        if (cells.Length > 1)
        {
            row.Price = cells[1];
        }

        return row;
    }
}

public static class Bill
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Add(Row row, int total) => total + int.Parse(row.Price) + (row.Note ?? "").Length;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Twice(Row row)
    {
        int price = int.Parse(row.Price);
        return price * 2;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int IfPriced(Row row) => row.Price is null ? 0 : int.Parse(row.Price);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int OrFree(Row row) => int.Parse(row.Price ?? "0");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Tried(Row row) => int.TryParse(row.Price, out int price) ? price : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Printed(Row row) => $"{row.Name}: {row.Price}";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int NameChecked(Row row) => string.IsNullOrEmpty(row.Name) ? 0 : int.Parse(row.Price);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Digits(Row row)
    {
        string price = row.Price;
        return price.Length;
    }
}
