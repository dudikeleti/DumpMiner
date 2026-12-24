// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Cards;

/// <summary>An <c>as</c> cast of an object of another type: the object is there, the cast's result is null.</summary>
public sealed class CardNumberProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Cards.PaymentReport.CardLine";

    private readonly List<Sale> _sales = [];

    public override string Name => "card-number";

    public override string Title => "One sale was paid by bank transfer, and the report treats every payment as a card.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, Method, MissingValue.Null,
        ValueSource.Local("card", Method),
        ValueSource.Cast("DumpMiner.CrashPrograms.Cards.CardPayment").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 36; i++)
        {
            _sales.Add(new Sale { Payment = i == 20 ? new BankTransfer { Account = "NL01" } : new CardPayment { Number = "4111-" + (1000 + i) } });
        }
    }

    public override void Repair() => _sales[20].Payment = _sales[0].Payment;

    public override void RepairDecoys() => _sales[20].Payment.Reference = "R-20";

    public override void Run()
    {
        foreach (Sale sale in _sales)
        {
            PaymentReport.CardLine(sale);
        }
    }
}

public abstract class SalePayment
{
    public string Reference { get; set; }
}

public sealed class CardPayment : SalePayment
{
    public string Number { get; set; }
}

public sealed class BankTransfer : SalePayment
{
    public string Account { get; set; }
}

public sealed class Sale
{
    public SalePayment Payment { get; set; }
}

public static class PaymentReport
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string CardLine(Sale sale)
    {
        var card = sale.Payment as CardPayment;
        return "Card " + card.Number.Trim();
    }
}
