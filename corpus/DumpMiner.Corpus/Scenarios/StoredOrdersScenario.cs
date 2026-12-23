// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Marketplace;
using static DumpMiner.Corpus.HeapQuestions;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Control case for heap queries over one type's fields: orders whose every field the program knows, next to objects
/// that a careless query would count with them.
/// </summary>
internal sealed class StoredOrdersScenario : Scenario
{
    private const int Orders = 600;
    private const int Dropped = 90;

    // Room for the dropped orders to stay on the heap uncollected.
    private const long NoGcBytes = 16 * 1024 * 1024;

    private static readonly string[] s_tenants = ["north", "South", "south", "ost", "west-2", "", "k\u00f6ln-\u6771", "north "];
    private static readonly DateTime s_opening = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly string s_orderType = typeof(Order).FullName!;
    private static readonly string s_productType = typeof(Product).FullName!;

    public override string Name => "stored-orders";

    public override string Title => "Orders with known field values (control)";

    public override string Description =>
        "Archive.Current keeps 600 orders of four types, Order and three derived from it, with fields of every kind: " +
        "enums, text, a typed ID, a nullable number, times, a boxed key and a reference to the buyer. OnlineOrder hides " +
        "Order's private field _origin with its own. Equal texts and boxed keys are separate objects. 90 more orders are " +
        "dropped but not yet collected, and Drafts.Order has the same simple name and fields. Some products were loaded " +
        "several times. The facts list queries with the answers the program worked out itself. Nothing is wrong.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var archive = Archive.Current = new Archive();
        archive.Orders.AddRange(Enumerable.Range(0, Orders).Select(Create));
        archive.Drafts.AddRange(Enumerable.Range(0, 40).Select(static i => new Marketplace.Drafts.Order(i, Copy(s_tenants[i % 3]))));

        // Product 0 is loaded once, product 1 twice and so on up to 12 times; six products have no SKU.
        archive.Products.AddRange(Enumerable.Range(0, 12).SelectMany(static sku => Enumerable.Range(0, sku + 1).Select(copy => new Product(Copy($"SKU-{sku:D3}"), copy))));
        archive.Products.AddRange(Enumerable.Range(0, 6).Select(static copy => new Product(null, copy)));

        // The answers take more memory than a region without collections has, so they are written before it starts, and
        // the dropped orders of that time are collected.
        List<int> dropped = Drop();
        JsonArray questions = Questions(archive, dropped);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        bool noGcRegion = GC.TryStartNoGCRegion(NoGcBytes);
        if (!Drop().SequenceEqual(dropped))
        {
            throw new InvalidOperationException("The orders dropped are not the ones the answers are about.");
        }

        return new JsonObject
        {
            ["noGcRegion"] = noGcRegion && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion,
            ["queries"] = questions,
            ["fields"] = Fields(archive),
        };
    }

    // On a thread that ends, so no stack in the dump keeps the address of a dropped order.
    private static List<int> Drop()
    {
        List<int> ids = [];
        ScenarioContext.StartThread("Imports", () => ids = CreateDropped()).Join();
        return ids;
    }

    private static List<int> CreateDropped()
    {
        List<int> ids = [];
        for (int i = Orders; i < Orders + Dropped; i++)
        {
            Order order = Create(i);
            if (order.GetType() == typeof(Order))
            {
                ids.Add(order.Id);
            }
        }

        return ids;
    }

    private static JsonArray Questions(Archive archive, List<int> dropped)
    {
        List<Order> orders = archive.Orders;
        Order[] plain = [.. orders.Where(static o => o.GetType() == typeof(Order))];
        var questions = new HeapQuestions();

        // Objects by field value: one condition on a field of each kind.
        List("status", Where("Status", "eq", "Paid"), static o => o.Status == OrderStatus.Paid);
        List("status-by-number", Where("Status", "eq", 5), static o => o.Status == OrderStatus.Paid);
        List("status-below-zero", Where("Status", "lt", 0), static o => o.Status == OrderStatus.Cancelled);
        List("status-range", Where("Status", "ge", "Submitted"), static o => o.Status >= OrderStatus.Submitted);
        List("handling-combined", Where("Handling", "eq", 3), static o => o.Handling == (Handling.Fragile | Handling.Cold));
        List("tenant", Where("TenantId", "eq", "south"), static o => o.TenantId == "south");
        List("tenant-any-case", Where("TenantId", "eq", "south", ignoreCase: true), static o => string.Equals(o.TenantId, "south", StringComparison.OrdinalIgnoreCase));
        List("tenant-not", Where("TenantId", "ne", "south"), static o => o.TenantId != "south");
        List("tenant-starts", Where("TenantId", "starts-with", "north"), static o => o.TenantId?.StartsWith("north", StringComparison.Ordinal) == true);
        List("tenant-ends", Where("TenantId", "ends-with", "st"), static o => o.TenantId?.EndsWith("st", StringComparison.Ordinal) == true);
        List("tenant-contains", Where("TenantId", "contains", "\u00f6ln-\u6771"), static o => o.TenantId?.IndexOf("\u00f6ln-\u6771", StringComparison.Ordinal) >= 0);
        List("tenant-empty", Where("TenantId", "eq", ""), static o => o.TenantId is { Length: 0 });
        List("tenant-null", Where("TenantId", "eq", null), static o => o.TenantId is null);
        List("batch", Where("BatchId", "eq", Batch(2).ToString()), static o => o.BatchId == Batch(2));
        List("typed-id", Where("Customer.Value", "eq", Customer(4).ToString("N")), static o => o.Customer.Value == Customer(4));
        List("amount-over", Where("Total.Amount", "gt", 250), static o => o.Total.Amount > 250m);
        List("amount-exact", Where("Total.Amount", "eq", 12.5), static o => o.Total.Amount == 12.5m);
        List("nullable-guid", Where("ParentBatch", "eq", Batch(1).ToString()), static o => o.ParentBatch == Batch(1));
        List("nullable-enum", Where("Previous", "eq", "Draft"), static o => o.Previous == OrderStatus.Draft);
#if !NETFRAMEWORK
        List("date", Where("ShipOn", "ge", "2026-04-02"), static o => o.ShipOn >= new DateOnly(2026, 4, 2));
        List("time-of-day", Where("Pickup", "lt", "09:30:00"), static o => o.Pickup < new TimeOnly(9, 30));
        List("native-int", Where("Handle", "eq", -1), static o => o.Handle == -1);
#endif
        List("discount-null", Where("Discount", "eq", null), static o => o.Discount is null);
        List("discount-zero", Where("Discount", "eq", 0), static o => o.Discount == 0);
        List("discount-not-zero", Where("Discount", "ne", 0), static o => o.Discount != 0);
        List("discount-under", Where("Discount", "lt", 10), static o => o.Discount < 10);
        List("deadline", Where("Deadline", "le", "00:30:00"), static o => o.Deadline <= TimeSpan.FromMinutes(30));
        List("created-before", Where("CreatedAt", "lt", "2026-03-01T10:00:00Z"), static o => o.CreatedAt < s_opening.AddHours(2));
        List("paid-from", Where("PaidAt", "ge", "2026-03-02T00:00:00+02:00"), static o => o.PaidAt >= new DateTimeOffset(2026, 3, 2, 0, 0, 0, TimeSpan.FromHours(2)));
        List("weight", Where("Weight", "ge", 3.75), static o => o.Weight >= 3.75);
        List("weight-zero", Where("Weight", "eq", 0), static o => o.Weight == 0);
        List("volume", Where("Volume", "lt", 0.5), static o => o.Volume < 0.5f);
        List("units", Where("Units", "gt", 8_589_934_592), static o => o.Units > 8_589_934_592);
        List("checksum", Where("Checksum", "gt", 9_223_372_036_854_775_807), static o => o.Checksum > long.MaxValue);
        List("shelf", Where("Shelf", "eq", -3), static o => o.Shelf == -3);
        List("lane", Where("Lane", "eq", "C"), static o => o.Lane == 'C');
        List("gift", Where("Gift", "eq", true), static o => o.Gift);
        List("boxed-number", Where("ExternalKey", "eq", 7), static o => o.ExternalKey is 7 or 7L);
        List("boxed-text", Where("ExternalKey", "eq", "7"), static o => o.ExternalKey is "7");
        List("through-reference", Where("Buyer.Address.City", "eq", "Utrecht"), static o => o.Buyer?.Address?.City == "Utrecht");
        List("null-on-the-way", Where("Buyer.Address.City", "eq", null), static o => o.Buyer?.Address?.City is null);
        List("hidden-field", Where("_origin", "eq", "import"), static o => o.Origin == "import");
        void List(string name, JsonObject condition, Func<Order, bool> matches) =>
            questions.List(name, Query(s_orderType, true, ["Id"], condition), orders.Where(matches), static o => [o.Id]);

        // Several conditions, exact and derived types, what is shown, and the order.
        questions.List("two-conditions", Query(s_orderType, true, ["Id", "TenantId", "Status"], Where("Status", "eq", "Paid"), Where("TenantId", "eq", "north")),
            orders.Where(static o => o is { Status: OrderStatus.Paid, TenantId: "north" }), static o => [o.Id, o.TenantId, o.Status]);
        questions.List("exact-type", Query(s_orderType, false, ["Id"], Where("Gift", "eq", true)), plain.Where(static o => o.Gift), static o => [o.Id]);
        questions.List("derived-field", Query(typeof(OnlineOrder).FullName!, true, ["Id", "Campaign", "_origin"], Where("Campaign", "ne", null)),
            orders.OfType<OnlineOrder>().Where(static o => o.Campaign is not null), static o => [o.Id, o.Campaign, o.Page]);
        questions.List("shown-values",
            Query(s_orderType, true,
                ["Id", "Handling", "BatchId", "Customer.Value", "Total.Amount", "Total.Currency", "Discount", "Deadline", "CreatedAt", "PaidAt", "Weight", "Volume", "Units", "Checksum", "Shelf", "Lane", "Gift", "ExternalKey", "Buyer.Country", "Buyer.Address.Floor"],
                Where("Id", "lt", 40)),
            orders.Where(static o => o.Id < 40),
            static o => [o.Id, o.Handling, o.BatchId, o.Customer.Value, o.Total.Amount, o.Total.Currency, o.Discount, o.Deadline, o.CreatedAt, o.PaidAt, o.Weight, o.Volume, o.Units, o.Checksum, o.Shelf, o.Lane, o.Gift, new Boxed(o.ExternalKey), o.Buyer?.Country, o.Buyer?.Address?.Floor]);
        JsonObject heaviest = Query(s_orderType, true, ["Id"], Where("Gift", "eq", false));
        heaviest["orderBy"] = "Id";
        questions.List("ordered", heaviest, orders.Where(static o => !o.Gift).OrderByDescending(static o => o.Id), static o => [o.Id], ordered: true);
        JsonObject oldest = Query(s_orderType, true, ["CreatedAt"]);
        oldest["orderBy"] = "CreatedAt";
        oldest["descending"] = false;
        questions.List("oldest-first", oldest, orders.OrderBy(static o => o.CreatedAt), static o => [o.CreatedAt], ordered: true);

        // Dead objects: the dropped orders are of the exact type, as the program counted only those.
        JsonObject dead = Query(s_orderType, false, ["Id"]);
        dead["from"]!["liveness"] = "dead";
        questions.List("dead", dead, dropped, static id => [id]);
        JsonObject all = Query(s_orderType, false, ["Id"]);
        all["from"]!["liveness"] = "all";
        questions.List("live-and-dead", all, plain.Select(static o => o.Id).Concat(dropped), static id => [id]);

        // Groups by a field of each kind, by several, and by the type.
        Group("by-tenant", ["TenantId"], static o => [o.TenantId]);
        Group("by-status", ["Status"], static o => [o.Status]);
        Group("by-batch", ["BatchId"], static o => [o.BatchId]);
        Group("by-typed-id", ["Customer.Value"], static o => [o.Customer.Value]);
        Group("by-discount", ["Discount"], static o => [o.Discount]);
        Group("by-amount", ["Total.Amount"], static o => [o.Total.Amount]);
        Group("by-previous", ["Previous"], static o => [o.Previous]);
        Group("by-parent", ["ParentBatch"], static o => [o.ParentBatch]);
#if !NETFRAMEWORK
        Group("by-date", ["ShipOn"], static o => [o.ShipOn]);
#endif
        Group("by-weight", ["Weight"], static o => [o.Weight == 0 ? 0.0 : o.Weight]);
        Group("by-day", ["CreatedAt"], static o => [o.CreatedAt]);
        Group("by-key", ["ExternalKey"], static o => [new Boxed(o.ExternalKey)]);
        Group("by-city", ["Buyer.Address.City"], static o => [o.Buyer?.Address?.City]);
        Group("by-two", ["TenantId", "Status"], static o => [o.TenantId, o.Status]);
        Group("by-origin", ["_origin"], static o => [o.Origin]);
        void Group(string name, string[] by, Func<Order, object?[]> keys) =>
            questions.Groups(name, GroupQuery(s_orderType, by), orders, keys);

        JsonObject units = GroupQuery(s_orderType, ["TenantId"], Where("Status", "eq", "Paid"));
        units["sum"] = "Units";
        questions.Groups("units-by-tenant", units, orders.Where(static o => o.Status == OrderStatus.Paid), static o => [o.TenantId], static o => o.Units);

        // The same key loaded again and again: a product without a SKU is not a copy of another.
        JsonObject repeated = GroupQuery(s_productType, ["Sku"], Where("Sku", "ne", null));
        repeated["minCount"] = 5;
        questions.Groups("repeated-keys", repeated, archive.Products.Where(static p => p.Sku is not null), static p => [p.Sku], minCount: 5);

        // The ready-made queries that ask about one type, with their defaults and with every parameter given.
        questions.List("ready-objects-by-field", Ready("objects-by-field", ("type", s_orderType), ("field", "Status"), ("value", "Paid")),
            orders.Where(static o => o.Status == OrderStatus.Paid), static o => [o.Status]);
        questions.List("ready-objects-by-field-all-given",
            Ready("objects-by-field", ("type", s_orderType), ("field", "TenantId"), ("op", "starts-with"), ("value", "SOUTH"), ("ignoreCase", true), ("derived", false)),
            plain.Where(static o => o.TenantId?.StartsWith("SOUTH", StringComparison.OrdinalIgnoreCase) == true), static o => [o.TenantId]);
        questions.List("ready-objects-by-field-null", Ready("objects-by-field", ("type", s_orderType), ("field", "TenantId"), ("value", null)),
            orders.Where(static o => o.TenantId is null), static o => [o.TenantId]);
        questions.Groups("ready-group-by-field", Ready("group-by-field", ("type", s_orderType), ("field", "TenantId")), orders, static o => [o.TenantId]);
        questions.Groups("ready-group-by-field-all-given", Ready("group-by-field", ("type", s_orderType), ("field", "Status"), ("minCount", 30), ("derived", false)),
            plain, static o => [o.Status], minCount: 30);
        questions.Groups("ready-repeated-keys", Ready("repeated-keys", ("type", s_productType), ("key", "Sku")),
            archive.Products.Where(static p => p.Sku is not null), static p => [p.Sku], minCount: 2);
        questions.Groups("ready-repeated-keys-all-given", Ready("repeated-keys", ("type", s_productType), ("key", "Sku"), ("copies", 9), ("derived", false)),
            archive.Products.Where(static p => p.Sku is not null), static p => [p.Sku], minCount: 9);
        return questions.ToJson();
    }

    private static JsonArray Fields(Archive archive)
    {
        var fields = new FieldLabels();
        fields.Add(typeof(Order), archive.Orders);
        fields.Add(typeof(OnlineOrder), archive.Orders.OfType<OnlineOrder>());
        fields.Add(typeof(Product), archive.Products);
        fields.Add(typeof(Order), archive.Orders.Select(static o => o.Buyer).OfType<object>(), "Buyer");
        fields.Add(typeof(Order), archive.Orders.Select(static o => o.Buyer?.Address).OfType<object>(), "Buyer.Address");
        return fields.ToJson();
    }

    private static JsonObject Query(string type, bool derived, string[] show, params JsonObject[] conditions)
    {
        var query = new JsonObject { ["from"] = new JsonObject { ["type"] = type, ["derived"] = derived }, ["show"] = Strings(show) };
        if (conditions.Length > 0)
        {
            query["where"] = new JsonArray([.. conditions]);
        }

        return query;
    }

    private static JsonObject GroupQuery(string type, string[] by, params JsonObject[] conditions)
    {
        JsonObject query = Query(type, true, [], conditions);
        query.Remove("show");
        query["groupBy"] = Strings(by);
        return query;
    }

    private static JsonArray Strings(string[] values) => new([.. values.Select(static v => (JsonNode)v)]);

    private static Order Create(int id)
    {
        string origin = Copy(id % 7 == 0 ? "import" : "shop");
        Order order = (id % 10) switch
        {
            < 5 => new Order(id, origin),
            < 8 => new OnlineOrder(id, origin, Copy(id % 3 == 0 ? "import" : "landing")) { Campaign = id % 4 == 0 ? null : Copy("spring") },
            8 => new BulkOrder<string>(id, origin, Copy("pallet")),
            _ => new BulkOrder<Money>(id, origin, new Money(id, Copy("EUR"))),
        };
        order.Status = Status(id);
        order.Handling = (Handling)(id % 8);
        order.TenantId = Tenant(id);
        order.BatchId = Batch(id % 5);
        order.ParentBatch = id % 4 == 0 ? null : Batch(id % 4);
        order.Previous = id % 5 == 0 ? null : Status(id + 3);
        order.Customer = new CustomerId(Customer(id % 9));
        order.Total = Total(id);
        order.Discount = Discount(id);
        order.Deadline = id % 3 == 0 ? null : TimeSpan.FromMinutes(id % 50);
        order.CreatedAt = Created(id);
        order.PaidAt = new DateTimeOffset(new DateTime(2026, 3, 1, 12, 0, 0).AddHours(id % 20), TimeSpan.FromHours((id % 5) - 2));
        order.Weight = (id % 6) switch { 0 => 0.0, 1 => -0.0, var other => other * 1.25 };
        order.Volume = id % 11 / 8f;
        order.Units = id % 8 == 0 ? 8_589_934_592L + id : id;
        order.Checksum = id % 12 == 0 ? ulong.MaxValue - (ulong)id : (ulong)id;
        order.Shelf = (sbyte)((id % 9) - 4);
        order.Lane = (char)('A' + (id % 5));
        order.Gift = id % 6 == 0;
#if !NETFRAMEWORK
        order.ShipOn = id % 7 == 0 ? null : new DateOnly(2026, 4, (id % 7) + 1);
        order.Pickup = new TimeOnly(8, 0).AddMinutes(id % 12 * 15);
        order.Handle = (id % 3) - 1;
#endif
        order.ExternalKey = Key(id);
        order.Buyer = BuyerOf(id);
        return order;
    }

    private static OrderStatus Status(int id) => (id % 13) switch
    {
        0 => OrderStatus.Cancelled,
        < 4 => OrderStatus.Draft,
        < 7 => OrderStatus.Submitted,
        < 11 => OrderStatus.Paid,
        11 => OrderStatus.Shipped,
        // A value the enum does not name.
        _ => (OrderStatus)99,
    };

    // Every ninth order has no tenant.
    private static string? Tenant(int id) => id % 9 == 8 ? null : Copy(s_tenants[((id * 5) + (id / 8)) % s_tenants.Length]);

    private static Guid Batch(int number) => new(number, 0x4d2, 0x162e, 1, 2, 3, 4, 5, 6, 7, 8);

    private static Guid Customer(int number) => new(0x10203040, 7, (short)number, 0xff, 0, 0xab, 0, 1, 0, 0, (byte)number);

    // Equal amounts of different scales: 12.5 and 12.50.
    private static Money Total(int id) => new((id % 4) switch { 0 => 12.5m, 1 => 12.50m, 2 => -id, _ => id * 1.1m }, Copy(id % 2 == 0 ? "EUR" : "USD"));

    private static int? Discount(int id) => (id % 5) switch { 0 => null, 1 => 0, var other => (other * 7) - 9 };

    // Comparing two times leaves their kinds out.
    private static DateTime Created(int id) => DateTime.SpecifyKind(s_opening.AddMinutes(id % 24 * 15), id % 2 == 0 ? DateTimeKind.Utc : DateTimeKind.Unspecified);

    // Keys with the text 7 of three types, which are different keys; each is an object of its own.
    private static object? Key(int id) => (id % 6) switch
    {
        0 => id % 60,
        1 => 7,
        2 => 7L,
        3 => Copy("7"),
        4 => Batch(id % 3),
        _ => null,
    };

    private static Buyer? BuyerOf(int id) => (id % 7) switch
    {
        0 => null,
        1 => new Buyer(Copy("NL"), null),
        var other => new Buyer(Copy("NL"), new Address(Copy(other < 4 ? "Utrecht" : "Delft"), (short)-other)),
    };

    /// <summary>A string object of its own with the same characters, so that equal texts are not one object.</summary>
    private static string Copy(string text) => text.Length == 0 ? text : new string(text.ToCharArray());
}
