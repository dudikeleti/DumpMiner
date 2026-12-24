// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using DumpMiner.CrashContract;
using TeaShop;

namespace DumpMiner.PracticeDump;

/// <summary>The practice dump's program, as one of the crash programs: what there is to find in its dump.</summary>
public sealed class TeaShopProgram : ComparedProgram, IMemberCode
{
    private const string CustomerOfOrder = "TeaShop.Order.Customer";

    private static readonly DateTime Morning = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Unspecified);

    private readonly ReceiptMailer _mailer = new();

    private IReadOnlyList<Order> _orders = [];

    public override string Name => "tea-shop";

    public override string Title => "26 of the day's 4,000 orders have no customer. All 26 came from a marketplace, and mailing the receipt of the first one reads the customer's address.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "TeaShop.ReceiptMailer.Send", MissingValue.Null, ValueSource.Field(CustomerOfOrder).AsKey());

    public override Assembly Code => typeof(Order).Assembly;

    public override IReadOnlyList<object?> Objects => _orders;

    public override IReadOnlyList<Trait> Traits => [Trait.Value(nameof(Order.Source))];

    public IReadOnlyList<MemberUse> Uses =>
    [
        new("TeaShop.Loyalty.AddPoints", static () => Loyalty.AddPoints(Imported())),
        new("TeaShop.ParcelLabel.For", static () => ParcelLabel.For(Imported())),
        new("TeaShop.OrderSearch.OfCustomer", static () => _ = OrderSearch.OfCustomer([Imported()], 1).ToList()),
        new("TeaShop.OrderSearch.Describe", static () => OrderSearch.Describe(Imported())),
    ];

    public IReadOnlyList<MemberChange> Sets =>
    [
        new("TeaShop.WebShop.CheckOut", static () => CheckedOut().Customer),
        new("TeaShop.Shop.Take", static () => Taken().Customer),
    ];

    public IReadOnlyList<MemberChange> Makes =>
    [
        new("TeaShop.WebShop.CheckOut", static () => CheckedOut().Customer),
        new("TeaShop.Shop.Take", static () => Taken().Customer),
        new("TeaShop.Marketplace.Import", static () => Imported().Customer),
    ];

    private Order First => _orders.First(static o => o.Customer is null);

    private static Customer Buyer => field ??= new Customer(1, "Ada Adler", "ada@example.com", new Address("Mill Lane 1", "Leeds"));

    public override void Arrange() => _orders = Today.Orders();

    public override void Repair() => First.Customer = Buyer;

    public override void RepairDecoys() => First.Coupon = "WINTER";

    public override void Run() => _mailer.Send(_orders[2_611]);

    private static Order Imported() => Marketplace.Import(2, "2026-12-01T21:14:00;quiet-otter-17;Tea;2;4.50");

    private static Order CheckedOut() => WebShop.CheckOut(3, Morning, Buyer, null, [new OrderLine("Tea", 1, 4.50m)]);

    private static Order Taken() => Shop.Take(4, OrderSource.Phone, Morning, Buyer, [new OrderLine("Mug", 1, 9.95m)]);
}
