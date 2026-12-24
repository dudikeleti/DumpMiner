// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Receipts;

/// <summary>A null field is passed as an argument, and the method it is passed to crashes on it.</summary>
public sealed class ReceiptHeaderProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Receipts.ReceiptPrinter.Header";

    private readonly ReceiptPrinter _printer = new();
    private readonly List<Receipt> _receipts = [];

    public override string Name => "receipt-header";

    public override string Title => "A cash sale has no buyer, and the receipt's header is printed for its buyer.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, Method, MissingValue.Null,
        ValueSource.Argument("buyer", Method).AsKey(),
        ValueSource.Field("DumpMiner.CrashPrograms.Receipts.Receipt.Buyer"));

    public override void Arrange()
    {
        for (int i = 0; i < 45; i++)
        {
            _receipts.Add(new Receipt { Number = i, Till = "Till " + (i % 4), Buyer = i == 40 ? null : new Buyer { Name = "Buyer " + i, Company = i % 5 == 0 ? "Acme" : null } });
        }
    }

    public override void Repair() => _receipts[40].Buyer = _receipts[1].Buyer;

    public override void RepairDecoys() => _receipts[40].Remark = "paid in cash";

    public override void Run()
    {
        foreach (Receipt receipt in _receipts)
        {
            _printer.Print(receipt);
        }
    }
}

public sealed class Buyer
{
    public string Name { get; set; }

    public string Company { get; set; }
}

public sealed class Receipt
{
    public int Number { get; set; }

    public string Till { get; set; }

    public string Remark { get; set; }

    public Buyer Buyer { get; set; }
}

public sealed class ReceiptPrinter
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Print(Receipt receipt)
    {
        string header = Header(receipt.Buyer, receipt.Till);
        return receipt.Remark is null ? header : header + receipt.Remark;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Header(Buyer buyer, string till)
    {
        string name = buyer.Name;
        return till + ": " + name + (buyer.Company ?? "");
    }
}
