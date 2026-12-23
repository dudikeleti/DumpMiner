// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Discounts;

/// <summary>A property on the path is null, next to another null that the statement handles.</summary>
public sealed class OrderDiscountProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Discounts.DiscountService.For";

    private readonly DiscountService _service = new();
    private List<Order> _orders;

    public override string Name => "order-discount";

    public override string Title => "An imported order has no customer, and its discount is read from the customer's tier.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, Method, MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Discounts.Order.Customer").AsKey());

    public override void Arrange() =>
        _orders = new OrderImport([.. Enumerable.Range(0, 40).Select(static i => new Customer { Id = i, Tier = i % 3 == 0 ? "gold" : "silver" })]).Read(60, unknownCustomerAt: 57);

    public override void Repair() => _orders[57].Customer = _orders[0].Customer;

    public override void RepairDecoys() => _orders[57].Coupon = new Coupon { Percent = 5 };

    public override void Run()
    {
        foreach (Order order in _orders)
        {
            _service.For(order);
        }
    }
}

public sealed class Customer
{
    public int Id { get; set; }

    public string Tier { get; set; }
}

public sealed class Coupon
{
    public decimal Percent { get; set; }
}

public sealed class Order
{
    public int Number { get; set; }

    public Customer Customer { get; set; }

    public Coupon Coupon { get; set; }

    public decimal Total { get; set; }
}

public sealed class OrderImport(IReadOnlyList<Customer> customers)
{
    public List<Order> Read(int count, int unknownCustomerAt)
    {
        List<Order> orders = [];
        for (int i = 0; i < count; i++)
        {
            int customerId = i == unknownCustomerAt ? 9_999 : i % customers.Count;
            orders.Add(new Order { Number = 1_000 + i, Customer = customers.FirstOrDefault(c => c.Id == customerId), Total = 10 + i });
        }

        return orders;
    }
}

public sealed class DiscountService
{
    private readonly Dictionary<string, decimal> _percentByTier = new() { ["gold"] = 10, ["silver"] = 5 };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public decimal For(Order order) =>
        order.Total * (_percentByTier[order.Customer.Tier] + (order.Coupon?.Percent ?? 0)) / 100;
}
