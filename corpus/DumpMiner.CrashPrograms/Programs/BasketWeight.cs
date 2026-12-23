// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Baskets;

/// <summary>An element of an array is null.</summary>
public sealed class BasketWeightProgram : CrashProgram
{
    private Basket _basket;

    public override string Name => "basket-weight";

    public override string Title => "An item was removed from a basket by clearing its place, and the basket's weight adds up every place.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Baskets.Basket.Weight", MissingValue.Null,
        ValueSource.Element("DumpMiner.CrashPrograms.Baskets.Basket.Items[4]").AsKey());

    public override void Arrange()
    {
        _basket = new Basket(8);
        _basket.Remove(4);
    }

    public override void Repair() => _basket.Items[4] = _basket.Items[0];

    public override void Run() => _basket.Weight();
}

public sealed class BasketItem
{
    public string Name;
    public int Grams;
}

public sealed class Basket
{
    public BasketItem[] Items;

    public Basket(int count)
    {
        Items = new BasketItem[count];
        for (int i = 0; i < count; i++)
        {
            Items[i] = new BasketItem { Name = "Item " + i, Grams = 100 * (i + 1) };
        }
    }

    public void Remove(int index) => Items[index] = null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Weight()
    {
        int grams = 0;
        for (int i = 0; i < Items.Length; i++)
        {
            grams += Items[i].Grams;
        }

        return grams;
    }
}
