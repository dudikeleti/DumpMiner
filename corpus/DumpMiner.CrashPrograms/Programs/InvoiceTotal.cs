// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Invoicing;

/// <summary>The list that a <c>foreach</c> goes through is null.</summary>
public sealed class InvoiceTotalProgram : CrashProgram
{
    private readonly List<Invoice> _invoices = [];

    public override string Name => "invoice-total";

    public override string Title => "A draft invoice has no list of lines, and its total goes through them.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Invoicing.InvoiceMath.Total", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Invoicing.Invoice.Lines").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 30; i++)
        {
            Invoice invoice = i == 22 ? Invoice.Draft(i) : Invoice.Open(i);
            _invoices.Add(invoice);
        }
    }

    public override void Repair() => _invoices[22].Lines = [];

    public override void RepairDecoys() => _invoices[22].PaidBy = "bank transfer";

    public override void Run()
    {
        foreach (Invoice invoice in _invoices)
        {
            InvoiceMath.Total(invoice, 21);
        }
    }
}

public sealed class InvoiceLine
{
    public int Quantity { get; set; }

    public decimal Price { get; set; }
}

public sealed class Invoice
{
    public int Number { get; set; }

    public string PaidBy { get; set; }

    public List<InvoiceLine> Lines { get; set; }

    public static Invoice Draft(int number) => new() { Number = number };

    public static Invoice Open(int number) => new() { Number = number, Lines = [new InvoiceLine { Quantity = 2, Price = number }] };
}

public static class InvoiceMath
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal Total(Invoice invoice, int taxPercent)
    {
        decimal total = 0;
        foreach (InvoiceLine line in invoice.Lines)
        {
            total += line.Quantity * line.Price;
        }

        return total + (total * taxPercent / 100);
    }
}
