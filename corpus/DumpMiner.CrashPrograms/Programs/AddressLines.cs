// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Addresses;

/// <summary>Two fields of one type are used the same way in one statement, and the second is null.</summary>
public sealed class AddressLinesProgram : CrashProgram
{
    private readonly List<Purchase> _purchases = [];

    public override string Name => "address-lines";

    public override string Title => "A purchase to collect in the shop has no shipping address, and the form is sized for both addresses.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Addresses.AddressForm.Width", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Addresses.Purchase.Shipping").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 50; i++)
        {
            _purchases.Add(new Purchase { Billing = new PostalAddress { City = "Delft" }, Shipping = i == 48 ? null : new PostalAddress { City = "Leiden" } });
        }
    }

    public override void Repair() => _purchases[48].Shipping = _purchases[48].Billing;

    public override void RepairDecoys()
    {
        _purchases[48].Gift = _purchases[48].Billing;
        _purchases[48].Billing.State = "ZH";
    }

    public override void Run()
    {
        foreach (Purchase purchase in _purchases)
        {
            AddressForm.Width(purchase);
        }
    }
}

public sealed class PostalAddress
{
    public string State { get; set; }

    public string City { get; set; }
}

public sealed class Purchase
{
    public PostalAddress Billing { get; set; }

    public PostalAddress Shipping { get; set; }

    public PostalAddress Gift { get; set; }
}

public static class AddressForm
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Width(Purchase purchase) => 4 + Math.Max(purchase.Billing.City.Length, purchase.Shipping.City.Length);
}
