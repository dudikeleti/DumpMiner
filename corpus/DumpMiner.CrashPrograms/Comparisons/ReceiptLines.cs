// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Registers;

/// <summary>The value is missing from an element of a list, whose array is longer than the list.</summary>
public sealed class ReceiptLinesProgram : ComparedProgram
{
    private readonly Receipt _receipt = new();

    public override string Name => "receipt-lines";

    public override string Title => "One of 40 lines of a receipt is null, and its price is read.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Registers.Register.PriceOf", MissingValue.Null,
        ValueSource.Element("DumpMiner.CrashPrograms.Registers.Receipt.Lines[23]").AsKey());

    public override IReadOnlyList<object> Objects => _receipt.Lines;

    public override void Arrange()
    {
        for (int i = 0; i < 40; i++)
        {
            _receipt.Lines.Add(i == 23 ? null : new ReceiptLine { Cents = 100 + i });
        }
    }

    public override void Repair() => _receipt.Lines[23] = _receipt.Lines[0];

    public override void Run() => Register.PriceOf(_receipt, 23);
}

public sealed class ReceiptLine
{
    public int Cents { get; init; }
}

public sealed class Receipt
{
    public List<ReceiptLine> Lines { get; } = new(100);
}

public static class Register
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int PriceOf(Receipt receipt, int line) => receipt.Lines[line].Cents;
}
