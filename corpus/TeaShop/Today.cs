// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace TeaShop;

/// <summary>The orders of one busy day before the holidays, the same ones every time.</summary>
public static class Today
{
    private const int Count = 4_000;
    private const int FirstNumber = 70_001;

    // The marketplace went live in the evening.
    private const int FirstFromMarketplace = 2_611;

    private static readonly DateTime Opening = new(2026, 12, 1, 7, 0, 0, DateTimeKind.Unspecified);

    private static readonly string[] FirstNames = ["Ada", "Ben", "Cleo", "Dov", "Eva", "Finn", "Gita", "Hugo", "Iris", "Jan", "Kim", "Lea", "Max", "Nina", "Omar"];
    private static readonly string[] LastNames = ["Adler", "Bakker", "Cohen", "Dietrich", "Evans", "Fischer", "Garcia", "Haddad", "Ito", "Jansen"];
    private static readonly string[] Streets = ["Mill Lane", "Station Road", "Canal Street", "Church Square", "Garden Row", "Harbour Way", "Bridge Street"];
    private static readonly string[] Cities = ["Amsterdam", "Bremen", "Ghent", "Leeds", "Porto"];
    private static readonly (string Name, decimal Price)[] Products = [("Tea", 4.50m), ("Coffee", 7.25m), ("Teapot", 32.00m), ("Mug", 9.95m), ("Biscuits", 3.80m), ("Honey", 6.40m), ("Kettle", 48.50m)];

    public static IReadOnlyList<Order> Orders()
    {
        List<Customer> customers = [.. Enumerable.Range(0, 750).Select(Customer)];
        List<Order> orders = new(Count);
        for (int i = 0; i < Count; i++)
        {
            orders.Add(Order(i, customers[i * 37 % customers.Count]));
        }

        return orders;
    }

    private static Order Order(int i, Customer customer)
    {
        int number = FirstNumber + i;
        DateTime placed = Opening.AddSeconds(i * 13);
        if (i >= FirstFromMarketplace && (i - FirstFromMarketplace) % 54 == 0)
        {
            (string product, decimal price) = Products[i % Products.Length];
            return Marketplace.Import(number, string.Create(CultureInfo.InvariantCulture, $"{placed:s};buyer-{i * 7919 % 100_000:D5};{product};{(i % 3) + 1};{price}"));
        }

        return (i % 10) switch
        {
            < 6 => WebShop.CheckOut(number, placed, customer, i % 17 == 0 ? "WINTER" : null, Lines(i)),
            < 8 => Shop.Take(number, OrderSource.Phone, placed, customer, Lines(i)),
            _ => Shop.Take(number, OrderSource.Counter, placed, customer, Lines(i)),
        };
    }

    private static OrderLine[] Lines(int i) =>
    [
        .. Enumerable.Range(0, (i % 4) + 1).Select(l =>
        {
            (string name, decimal price) = Products[(i + (l * 3)) % Products.Length];
            return new OrderLine(name, ((i + l) % 3) + 1, price);
        }),
    ];

    private static Customer Customer(int i)
    {
        string first = FirstNames[i % FirstNames.Length];
        string last = LastNames[i / FirstNames.Length % LastNames.Length];
        Address address = new($"{Streets[i % Streets.Length]} {(i % 90) + 1}", Cities[i % Cities.Length]);
        return new Customer(1_000 + i, $"{first} {last}", $"{first}.{last}.{i}@example.com".ToLowerInvariant(), address);
    }
}
