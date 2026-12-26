// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class SimilarTypesTests
{
    private static readonly string[] s_types =
    [
        "Shop.Sales.OrderLine", "Shop.Sales.Order", "Shop.Archive.Order", "Shop.Sales.Order[]", "Shop.Cart+Item", "Shop.Cart+<>c",
        "System.Collections.Generic.List<Shop.Sales.Invoice>", "System.String", "Shop.Sales.Order",
    ];

    [Theory]
    [InlineData("Order", "Shop.Sales.Order", "Shop.Archive.Order", "Shop.Sales.Order[]", "Shop.Sales.OrderLine")]
    [InlineData("shop.archive.order", "Shop.Archive.Order", "Shop.Sales.Order", "Shop.Sales.Order[]", "Shop.Sales.OrderLine")]
    [InlineData("Other.Item", "Shop.Cart+Item")]
    [InlineData("list", "System.Collections.Generic.List<Shop.Sales.Invoice>")]
    [InlineData("List<Shop.Order>", "System.Collections.Generic.List<Shop.Sales.Invoice>")]
    [InlineData("string", "System.String")]
    [InlineData("Shop.Ordr", "Shop.Sales.Order", "Shop.Archive.Order")]
    [InlineData("Shop.Odrer", "Shop.Sales.Order", "Shop.Archive.Order")]
    [InlineData("Shop.Orderr", "Shop.Sales.Order", "Shop.Archive.Order")]
    [InlineData("Shop.Archive.Ordr", "Shop.Archive.Order", "Shop.Sales.Order")]
    [InlineData("OrderLane", "Shop.Sales.OrderLine")]
    [InlineData("orders", "Shop.Sales.Order", "Shop.Archive.Order")]
    public void Names_that_resemble_the_one_asked_for_come_closest_first(string name, params string[] similar) =>
        Assert.Equal(similar, SimilarTypes.To(name, s_types));

    [Theory]
    [InlineData("Shop.Sales.Order")]
    [InlineData("Invoice")]
    [InlineData("Orrde")]
    [InlineData("Itm")]
    [InlineData("Shop.Sales")]
    [InlineData("in")]
    [InlineData("")]
    public void A_name_that_is_there_or_resembles_none_gets_no_suggestions(string name) => Assert.Empty(SimilarTypes.To(name, s_types));
}
