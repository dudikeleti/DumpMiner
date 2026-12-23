// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.StockCatalog;

/// <summary>A method that returns null when it finds nothing, and its callers.</summary>
public sealed class StockCatalogProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.StockCatalog";

    private Catalog _catalog;
    private int _id;

    public override string Name => "stock-catalog";

    public override string Title => "An item was removed from the catalog, and the price tag reads the price of what the search returns.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Shelf.Tag", MissingValue.Null,
        ValueSource.Return(At + ".Catalog.Find").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Shelf.Price", static () => Shelf.Price(Full(), 99)),
        new(At + ".Shelf.PriceOrZero", static () => Shelf.PriceOrZero(Full(), 99)),
        new(At + ".Shelf.NameOf", static () => Shelf.NameOf(Full(), 99)),
        new(At + ".Shelf.AskTwice", static () => Shelf.AskTwice(Full(), 99)),
        new(At + ".Shelf.OtherAsked", static () => Shelf.OtherAsked(Full(), 1, 99)),
        new(At + ".Shelf.Total", static () => Shelf.Total(Full(), [1, 99])),
        new(At + ".Shelf.TotalOfKnown", static () => Shelf.TotalOfKnown(Full(), [1, 99])),
        new(At + ".Shelf.Exists", static () => Shelf.Exists(Full(), 99)),
        new(At + ".Shelf.PassOn", static () => Shelf.PassOn(Full(), 99)),
        new(At + ".Shelf.Cheapest", static () => Shelf.Cheapest(Full(), 99)),
    ];

    public override void Arrange() => (_catalog, _id) = (Full(), 99);

    public override void Repair() => _id = 1;

    public override void RepairDecoys() => _catalog.Currency = "EUR";

    public override void Run() => Shelf.Tag(_catalog, _id);

    private static Catalog Full() => new([new Item { Id = 1, Price = 5 }, new Item { Id = 2, Price = 7 }]);
}

public sealed class Item
{
    public int Id { get; init; }

    public int Price { get; init; }

    public string Name { get; init; } = "Item";
}

public sealed class Catalog(List<Item> items)
{
    public string Currency { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Item Find(int id)
    {
        foreach (Item item in items)
        {
            if (item.Id == id)
            {
                return item;
            }
        }

        return null;
    }
}

public static class Shelf
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Tag(Catalog catalog, int id) => catalog.Find(id).Price + (catalog.Currency ?? "");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Price(Catalog catalog, int id)
    {
        Item item = catalog.Find(id);
        return item.Price;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int PriceOrZero(Catalog catalog, int id) => catalog.Find(id)?.Price ?? 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string NameOf(Catalog catalog, int id)
    {
        if (catalog.Find(id) is not { } item)
        {
            return "unknown";
        }

        return item.Name;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string AskTwice(Catalog catalog, int id) => catalog.Find(id) != null ? catalog.Find(id).Name : "";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string OtherAsked(Catalog catalog, int id, int other) => catalog.Find(id) != null ? catalog.Find(other).Name : "";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Total(Catalog catalog, int[] ids)
    {
        int total = 0;
        foreach (int id in ids)
        {
            total += catalog.Find(id).Price;
        }

        return total;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int TotalOfKnown(Catalog catalog, int[] ids)
    {
        int total = 0;
        foreach (int id in ids)
        {
            Item item = catalog.Find(id);
            total += item is null ? 0 : item.Price;
        }

        return total;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Exists(Catalog catalog, int id) => catalog.Find(id) is not null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string PassOn(Catalog catalog, int id) => Describe(catalog.Find(id));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Cheapest(Catalog catalog, int id)
    {
        Item best = catalog.Find(id);
        Item other = catalog.Find(1);
        return other.Price < best.Price ? other.Price : best.Price;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Describe(Item item) => item is null ? "" : item.Name;
}
