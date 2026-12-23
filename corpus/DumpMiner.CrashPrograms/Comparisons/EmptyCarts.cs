// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Carts;

/// <summary>The objects that miss the value each have a collection of their own, all empty.</summary>
public sealed class EmptyCartsProgram : ComparedProgram
{
    private readonly List<Cart> _carts = [];

    public override string Name => "empty-carts";

    public override string Title => "No summary is made for a cart without lines, and the total of one of the 10 empty carts is read from its summary.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Carts.CartTotals.Of", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Carts.Cart._summary").AsKey());

    public override IReadOnlyList<object> Objects => _carts;

    public override IReadOnlyList<Trait> Traits => [Trait.Empty("_lines")];

    public override void Arrange()
    {
        for (int i = 0; i < 260; i++)
        {
            var cart = new Cart(i);
            if (i % 26 != 9)
            {
                cart._lines.AddRange(Enumerable.Range(0, 1 + (i % 6)).Select(static l => $"Line {l}"));
                cart._summary = new CartSummary { Total = 3 * i };
            }

            _carts.Add(cart);
        }
    }

    public override void Repair() => _carts[139]._summary = _carts[0]._summary;

    public override void Run() => CartTotals.Of(_carts[139]);
}

public sealed class CartSummary
{
    public decimal Total;
}

public sealed class Cart(int id)
{
    public readonly int _id = id;
    public readonly List<string> _lines = [];
    public CartSummary _summary;
}

public static class CartTotals
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal Of(Cart cart) => cart._summary.Total;
}
