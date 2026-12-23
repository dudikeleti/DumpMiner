// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Gifts;

/// <summary>The objects that miss the value each reference another object, all of one type.</summary>
public sealed class GiftReceiptsProgram : ComparedProgram
{
    private readonly List<Purchase> _purchases = [];

    public override string Name => "gift-receipts";

    public override string Title => "Purchases paid with a gift card have no receipt, and one is refunded by its receipt's number.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Gifts.RefundDesk.NumberOf", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Gifts.Purchase.Receipt").AsKey());

    public override IReadOnlyList<object> Objects => _purchases;

    public override IReadOnlyList<Trait> Traits => [Trait.Type("PaidWith")];

    public override void Arrange()
    {
        for (int i = 0; i < 270; i++)
        {
            bool gift = i % 18 == 5;
            _purchases.Add(new Purchase
            {
                PaidWith = gift ? new GiftCard { Code = $"G{i}" } : i % 2 == 0 ? new BankCard { LastDigits = i % 100 } : new Transfer { Reference = $"T{i}" },
                Receipt = gift ? null : new Receipt { Number = 70_000 + i },
                Cents = 500 + (i * 71 % 4_001),
            });
        }
    }

    public override void Repair() => _purchases[95].Receipt = new Receipt { Number = 1 };

    public override void Run() => RefundDesk.NumberOf(_purchases[95]);
}

public abstract class PaymentMeans;

public sealed class GiftCard : PaymentMeans
{
    public string Code { get; init; }
}

public sealed class BankCard : PaymentMeans
{
    public int LastDigits { get; init; }
}

public sealed class Transfer : PaymentMeans
{
    public string Reference { get; init; }
}

public sealed class Receipt
{
    public int Number { get; init; }
}

public sealed class Purchase
{
    public PaymentMeans PaidWith { get; init; }

    public Receipt Receipt { get; set; }

    public int Cents { get; init; }
}

public static class RefundDesk
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int NumberOf(Purchase purchase) => purchase.Receipt.Number;
}
