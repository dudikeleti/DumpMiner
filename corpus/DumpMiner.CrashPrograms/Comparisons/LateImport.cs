// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.OrderImports;

/// <summary>A few objects miss the value, and all of them came from one place, as did a few of the others.</summary>
public sealed class LateImportProgram : ComparedProgram
{
    private readonly List<Order> _orders = [];

    public override string Name => "late-import";

    public override string Title => "Three of 420 orders have no customer. All three were imported, and the greeting of one reads the customer's name.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.OrderImports.Greeting.For", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.OrderImports.Order.Customer").AsKey());

    public override IReadOnlyList<object> Objects => _orders;

    public override IReadOnlyList<Trait> Traits => [Trait.Value("Source")];

    public override void Arrange()
    {
        Customer[] customers = [.. Enumerable.Range(0, 50).Select(static i => new Customer { Name = $"Customer {i}" })];
        for (int i = 0; i < 420; i++)
        {
            bool unknown = i is 111 or 257 or 398;
            _orders.Add(new Order
            {
                Number = 1_000 + i,
                Customer = unknown ? null : customers[i * 7 % customers.Length],
                Source = unknown || i is 20 or 75 or 160 or 301 or 415 ? OrderSource.Import : (OrderSource)(i % 3),
                Total = 10 + (i * 37 % 211),
            });
        }
    }

    public override void Repair() => _orders[257].Customer = _orders[0].Customer;

    public override void RepairDecoys() => _orders[257].Coupon = "WELCOME";

    public override void Run() => Greeting.For(_orders[257]);
}

public enum OrderSource
{
    Web,
    Phone,
    Shop,
    Import,
}

public sealed class Customer
{
    public string Name { get; set; }
}

public sealed class Order
{
    public int Number { get; set; }

    public Customer Customer { get; set; }

    public OrderSource Source { get; set; }

    public string Coupon { get; set; }

    public decimal Total { get; set; }
}

public static class Greeting
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string For(Order order) => "Dear " + order.Customer.Name + (order.Coupon is null ? "" : ", thank you for using " + order.Coupon);
}
