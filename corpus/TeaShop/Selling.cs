// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace TeaShop;

public static class WebShop
{
    public static Order CheckOut(int number, DateTime placed, Customer customer, string coupon, IReadOnlyList<OrderLine> basket) =>
        new(number, OrderSource.Web, placed, basket) { Customer = customer, Coupon = coupon };
}

public static class Shop
{
    public static Order Take(int number, OrderSource source, DateTime placed, Customer customer, IReadOnlyList<OrderLine> lines)
    {
        Order order = new(number, source, placed, lines);
        order.Customer = customer;
        return order;
    }
}

/// <summary>Orders that a marketplace took for the shop. Of the buyer it only gives an alias.</summary>
public static class Marketplace
{
    /// <param name="number">The shop's number for the order.</param>
    /// <param name="line">A line of the feed, such as <c>2026-12-01T21:14:00;quiet-otter-17;Tea;2;4.50</c>.</param>
    public static Order Import(int number, string line)
    {
        string[] fields = line.Split(';');
        DateTime placed = DateTime.Parse(fields[0], CultureInfo.InvariantCulture);
        OrderLine[] lines = [new(fields[2], int.Parse(fields[3], CultureInfo.InvariantCulture), decimal.Parse(fields[4], CultureInfo.InvariantCulture))];
        return new Order(number, OrderSource.Marketplace, placed, lines);
    }
}
