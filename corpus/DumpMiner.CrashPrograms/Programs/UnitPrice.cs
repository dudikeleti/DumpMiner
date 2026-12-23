// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Prices;

/// <summary>A <c>decimal</c> is divided by a count that is zero: the division is a method of the library.</summary>
public sealed class UnitPriceProgram : CrashProgram
{
    private readonly List<PriceLine> _lines = [];

    public override string Name => "unit-price";

    public override string Title => "A line for free samples has a quantity of zero, and the price of one divides by it.";

    public override CrashLabel Label { get; } = new(CrashLabel.DivideByZero, "DumpMiner.CrashPrograms.Prices.PriceList.UnitPrice", MissingValue.Zero,
        ValueSource.Argument("d2", "System.Decimal.op_Division"),
        ValueSource.Field("DumpMiner.CrashPrograms.Prices.PriceLine.Quantity").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 40; i++)
        {
            _lines.Add(new PriceLine { Product = "Product " + i, Total = i * 2.5m, Discount = i % 3, Quantity = i == 33 ? 0 : 1 + (i % 6) });
        }
    }

    public override void Repair() => _lines[33].Quantity = 1;

    public override void RepairDecoys() => _lines[33].Discount = 1;

    public override void Run()
    {
        foreach (PriceLine line in _lines)
        {
            PriceList.UnitPrice(line);
        }
    }
}

public sealed class PriceLine
{
    public string Product { get; set; }

    public decimal Total { get; set; }

    public decimal Discount { get; set; }

    public int Quantity { get; set; }
}

public static class PriceList
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal UnitPrice(PriceLine line) => (line.Total - line.Discount) / line.Quantity;
}
