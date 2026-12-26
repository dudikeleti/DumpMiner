// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace TeaShop;

public sealed class Order(int number, OrderSource source, DateTime placed, IReadOnlyList<OrderLine> lines)
{
    public int Number { get; } = number;

    public OrderSource Source { get; } = source;

    public DateTime Placed { get; } = placed;

    public IReadOnlyList<OrderLine> Lines { get; } = lines;

    public Customer Customer { get; set; }

    public string Coupon { get; set; }

    public decimal Total => Lines.Sum(static l => l.Quantity * l.Price);
}

public enum OrderSource
{
    Web,
    Phone,
    Counter,
    Marketplace,
}

public sealed record OrderLine(string Product, int Quantity, decimal Price);

public sealed class Customer(int id, string name, string email, Address address)
{
    public int Id { get; } = id;

    public string Name { get; } = name;

    public string Email { get; } = email;

    public Address Address { get; } = address;

    public int Points { get; set; }
}

public sealed record Address(string Street, string City);
