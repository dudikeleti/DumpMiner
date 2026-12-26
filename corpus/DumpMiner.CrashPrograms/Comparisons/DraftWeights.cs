// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Drafts;

/// <summary>The missing value is a zero that many objects have, all of them in the same state.</summary>
public sealed class DraftWeightsProgram : ComparedProgram
{
    private readonly Product[] _products = new Product[300];

    public override string Name => "draft-weights";

    public override string Title => "The 40 products that are drafts have no weight yet, and the price of one is divided by it.";

    public override CrashLabel Label { get; } = new(CrashLabel.DivideByZero, "DumpMiner.CrashPrograms.Drafts.PriceTag.PerKilo", MissingValue.Zero,
        ValueSource.Field("DumpMiner.CrashPrograms.Drafts.Product.Grams").AsKey());

    public override IReadOnlyList<object> Objects => _products;

    public override IReadOnlyList<Trait> Traits => [Trait.Value("IsDraft")];

    public override void Arrange()
    {
        for (int i = 0; i < _products.Length; i++)
        {
            bool draft = i % 8 == 3 || i is 100 or 200;
            _products[i] = new Product { Id = i, IsDraft = draft, Grams = draft ? 0 : 100 + (i % 17 * 50), Cents = 100 + (i * 31 % 877), Shelf = (short)(i % 12) };
        }
    }

    public override void Repair() => _products[43].Grams = 250;

    public override void Run() => PriceTag.PerKilo(_products[43]);
}

public sealed class Product
{
    public int Id;
    public bool IsDraft;
    public int Grams;
    public int Cents;
    public short Shelf;
}

public static class PriceTag
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int PerKilo(Product product) => product.Cents * 1_000 / product.Grams;
}
