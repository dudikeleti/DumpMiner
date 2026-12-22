// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Marketplace;

internal enum OrderStatus
{
    Cancelled = -1,
    Draft = 0,
    Submitted = 1,
    Paid = 5,
    Shipped = 10,
}

[Flags]
internal enum Handling : byte
{
    None = 0,
    Fragile = 1,
    Cold = 2,
    Insured = 4,
}

/// <summary>A typed ID: a struct around the value that matters.</summary>
internal readonly struct CustomerId(Guid value)
{
    public Guid Value { get; } = value;
}

internal readonly struct Money(decimal amount, string currency)
{
    public decimal Amount { get; } = amount;
    public string Currency { get; } = currency;
}

internal sealed class Address(string city, short floor)
{
    public string City { get; } = city;
    public short Floor { get; } = floor;
}

internal sealed class Buyer(string country, Address? address)
{
    public string Country { get; } = country;
    public Address? Address { get; } = address;
}

/// <summary>A generic base type, whose field's type is a type argument.</summary>
internal abstract class Entity<TKey>(TKey id)
{
    public TKey Id { get; } = id;
}

/// <summary>An order, with a field of each kind a query compares or groups by.</summary>
internal class Order(int id, string origin) : Entity<int>(id)
{
    // OnlineOrder has a private field of the same name.
    private readonly string _origin = origin;

    public OrderStatus Status { get; set; }
    public OrderStatus? Previous { get; set; }
    public Handling Handling { get; set; }
    public string? TenantId { get; set; }
    public Guid BatchId { get; set; }
    public Guid? ParentBatch { get; set; }
    public CustomerId Customer { get; set; }
    public Money Total { get; set; }
    public int? Discount { get; set; }
    public TimeSpan? Deadline { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTimeOffset PaidAt { get; set; }
    public double Weight { get; set; }
    public float Volume { get; set; }
    public long Units { get; set; }
    public ulong Checksum { get; set; }
    public sbyte Shelf { get; set; }
    public char Lane { get; set; }
    public bool Gift { get; set; }
#if !NETFRAMEWORK
    public DateOnly? ShipOn { get; set; }
    public TimeOnly Pickup { get; set; }
    public nint Handle { get; set; }
#endif

    /// <summary>The order's key in another system: a boxed number, a string or an object.</summary>
    public object? ExternalKey { get; set; }

    public Buyer? Buyer { get; set; }

    public string Origin => _origin;
}

/// <summary>Hides its base type's private field with one of its own that holds something else.</summary>
internal sealed class OnlineOrder(int id, string origin, string page) : Order(id, origin)
{
    private readonly string _origin = page;

    public string? Campaign { get; init; }

    public string Page => _origin;
}

/// <summary>A generic order: the runtime has one method table for its instantiations over reference types and one for each over a value type.</summary>
internal sealed class BulkOrder<TLine>(int id, string origin, TLine line) : Order(id, origin)
{
    public TLine Line { get; } = line;
}

/// <summary>A product loaded from the database; the program loads some of them again and again.</summary>
internal sealed class Product(string? sku, int revision)
{
    public string? Sku { get; } = sku;
    public int Revision { get; } = revision;
}

internal sealed class Archive
{
    public static Archive? Current { get; set; }

    public List<Order> Orders { get; } = [];
    public List<Product> Products { get; } = [];
    public List<Drafts.Order> Drafts { get; } = [];
}
