// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DumpMiner.Corpus.Scenarios.Shop;

internal enum OrderStatus
{
    Placed,
    Exported,
}

internal sealed class Order
{
    public int Id { get; set; }

    public string Number { get; set; } = "";

    public string CustomerEmail { get; set; } = "";

    public string ShipTo { get; set; } = "";

    public OrderStatus Status { get; set; }

    public DateTime PlacedAt { get; set; }

    public DateTime? ExportedAt { get; set; }

    public decimal Total { get; set; }

    public List<OrderLine> Lines { get; } = [];
}

internal sealed class OrderLine
{
    public int Id { get; set; }

    public int OrderId { get; set; }

    public string Sku { get; set; } = "";

    public int Quantity { get; set; }

    public decimal UnitPrice { get; set; }
}

/// <summary>The shop's database context, registered with <c>AddDbContext</c>: a new one for each scope.</summary>
internal class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Order>().HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId);
}

/// <summary>
/// The shop's database: SQLite in memory, shared by every connection of the process while one stays open, as a database
/// server outside the process would keep its rows.
/// </summary>
internal sealed class ShopDatabase
{
    public const int LinesPerOrder = 3;

    // The databases live until the process ends.
    private static readonly List<SqliteConnection> Keepers = [];

    private ShopDatabase(string connectionString) => ConnectionString = connectionString;

    public string ConnectionString { get; }

    /// <summary>Creates the schema and fills it with <paramref name="orders"/> placed orders, each with <see cref="LinesPerOrder"/> lines.</summary>
    public static ShopDatabase Create(string name, int orders)
    {
        var database = new ShopDatabase(new SqliteConnectionStringBuilder
        {
            DataSource = name,
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
            DefaultTimeout = 3600,
        }.ToString());
        var keeper = new SqliteConnection(database.ConnectionString);
        keeper.Open();
        lock (Keepers)
        {
            Keepers.Add(keeper);
        }

        using (var context = new ShopContext(new DbContextOptionsBuilder<ShopContext>().UseSqlite(database.ConnectionString).Options))
        {
            context.Database.EnsureCreated();
        }

        using SqliteTransaction transaction = keeper.BeginTransaction();
        using SqliteCommand order = keeper.CreateCommand();
        order.CommandText = "INSERT INTO Orders (Id, Number, CustomerEmail, ShipTo, Status, PlacedAt, Total) VALUES ($id, $number, $email, $shipTo, 0, $placedAt, $total)";
        using SqliteCommand line = keeper.CreateCommand();
        line.CommandText = "INSERT INTO OrderLine (OrderId, Sku, Quantity, UnitPrice) VALUES ($order, $sku, $quantity, $price)";
        var placed = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);
        for (int id = 1; id <= orders; id++)
        {
            order.Parameters.Clear();
            order.Parameters.AddWithValue("$id", id);
            order.Parameters.AddWithValue("$number", string.Create(CultureInfo.InvariantCulture, $"SO-2026-{id:D7}"));
            order.Parameters.AddWithValue("$email", string.Create(CultureInfo.InvariantCulture, $"customer{id % 9_000:D4}@example.com"));
            order.Parameters.AddWithValue("$shipTo", string.Create(CultureInfo.InvariantCulture, $"{id % 400 + 1} Harbour Street, Unit {id % 37 + 1}, Rotterdam"));
            order.Parameters.AddWithValue("$placedAt", placed.AddMinutes(id));
            order.Parameters.AddWithValue("$total", 59.97m + (id % 100));
            order.ExecuteNonQuery();
            for (int i = 0; i < LinesPerOrder; i++)
            {
                line.Parameters.Clear();
                line.Parameters.AddWithValue("$order", id);
                line.Parameters.AddWithValue("$sku", string.Create(CultureInfo.InvariantCulture, $"SKU-{(id + i) % 500:D4}"));
                line.Parameters.AddWithValue("$quantity", i + 1);
                line.Parameters.AddWithValue("$price", 19.99m);
                line.ExecuteNonQuery();
            }
        }

        transaction.Commit();
        return database;
    }

    /// <summary>Opens a connection that holds the database's write lock until the process ends, as a long report or backup would.</summary>
    public void HoldWriteLock()
    {
        var holder = new SqliteConnection(ConnectionString);
        holder.Open();
        using SqliteCommand begin = holder.CreateCommand();
        begin.CommandText = "BEGIN IMMEDIATE";
        begin.ExecuteNonQuery();
        lock (Keepers)
        {
            Keepers.Add(holder);
        }
    }

    /// <summary>
    /// Builds the shop's worker service, as its <c>Program.cs</c> would, with <paramref name="services"/> added, and starts it on
    /// a thread of its own that blocks in <c>host.Run()</c>, as a real service's main thread does.
    /// </summary>
    public IHost StartHost(Action<IServiceCollection> services)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });

        // The scenario's standard output is the generator's channel.
        builder.Logging.Services.RemoveAll<ILoggerProvider>();
        builder.Services.AddDbContext<ShopContext>(options => options.UseSqlite(ConnectionString));
        services(builder.Services);
        IHost host = builder.Build();

        var started = new ManualResetEventSlim();
        host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.Register(started.Set);
        ScenarioContext.StartThread("Shop service", host.Run);
        if (!started.Wait(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("The shop's service did not start within 30 s.");
        }

        return host;
    }
}

/// <summary>
/// Exports placed orders to the ERP in batches, then polls for new ones every minute. The defect: it is a singleton, as
/// every hosted service is, and takes the scoped <see cref="ShopContext"/> in its constructor, so it keeps the one context
/// the host's root scope made for it, which tracks every order and line it ever loaded.
/// </summary>
internal sealed class OrderExportWorker(ShopContext db) : BackgroundService
{
    public const int BatchSize = 2_000;

    private readonly ShopContext _db = db;
    private int _exported;
    private int _idle;

    public int Exported => Volatile.Read(ref _exported);

    /// <summary>Whether the worker has exported every placed order and waits for new ones.</summary>
    public bool Idle => Volatile.Read(ref _idle) != 0;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (await ExportBatchAsync(stoppingToken).ConfigureAwait(false) < BatchSize)
            {
                Volatile.Write(ref _idle, 1);
                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<int> ExportBatchAsync(CancellationToken cancellationToken)
    {
        List<Order> batch = await _db.Orders
            .Include(o => o.Lines)
            .Where(o => o.Status == OrderStatus.Placed)
            .OrderBy(o => o.Id)
            .Take(BatchSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        DateTime now = DateTime.UtcNow;
        foreach (Order order in batch)
        {
            order.Status = OrderStatus.Exported;
            order.ExportedAt = now;
        }

        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Add(ref _exported, batch.Count);
        return batch.Count;
    }
}

/// <summary>Makes the orders of an import.</summary>
internal static class ShopOrders
{
    private static readonly DateTime Placed = new(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

    public static Order New(string source, int number)
    {
        var order = new Order
        {
            Number = string.Create(CultureInfo.InvariantCulture, $"{source}-2026-{number:D7}"),
            CustomerEmail = string.Create(CultureInfo.InvariantCulture, $"buyer{number % 9_000:D4}@example.com"),
            ShipTo = string.Create(CultureInfo.InvariantCulture, $"{number % 400 + 1} Canal Road, Unit {number % 37 + 1}, Utrecht"),
            PlacedAt = Placed.AddSeconds(number),
            Total = 59.97m + (number % 100),
        };
        for (int line = 0; line < ShopDatabase.LinesPerOrder; line++)
        {
            order.Lines.Add(new OrderLine { Sku = string.Create(CultureInfo.InvariantCulture, $"SKU-{(number + line) % 500:D4}"), Quantity = line + 1, UnitPrice = 19.99m });
        }

        return order;
    }
}

/// <summary>The nightly import of the orders a marketplace sold: one unit of work, with a context of its own scope.</summary>
internal static class MarketplaceImport
{
    private static int s_saving;

    /// <summary>Whether the import has added its orders and started to save them.</summary>
    public static bool Saving => Volatile.Read(ref s_saving) != 0;

    public static void Run(IServiceProvider services, int orders)
    {
        using IServiceScope scope = services.CreateScope();
        ShopContext db = scope.ServiceProvider.GetRequiredService<ShopContext>();
        for (int i = 1; i <= orders; i++)
        {
            db.Orders.Add(ShopOrders.New("MP", i));
        }

        // A transaction of its own, so a failed import saves nothing: Microsoft.Data.Sqlite begins it with BEGIN IMMEDIATE,
        // which waits for the database's write lock before SaveChanges builds a single command.
        Volatile.Write(ref s_saving, 1);
        using IDbContextTransaction transaction = db.Database.BeginTransaction();
        db.SaveChanges();
        transaction.Commit();
    }
}

/// <summary>
/// Imports the settled orders of a payment provider, a file at a time, and saves every few hundred. The defect: it uses one
/// context for all files and never clears it, so it still tracks every order that it saved.
/// </summary>
internal sealed class SettlementJob(ShopContext db, int files)
{
    public const int OrdersPerFile = 500;

    private readonly ShopContext _db = db;
    private readonly ManualResetEventSlim _nextFile = new();
    private int _imported;

    /// <summary>The job of this process.</summary>
    public static SettlementJob? Current { get; set; }

    /// <summary>Whether the job has imported every file and waits for the next.</summary>
    public bool Waits => Volatile.Read(ref _imported) == files;

    public void Run()
    {
        while (true)
        {
            if (Waits)
            {
                _nextFile.Wait();
            }

            for (int i = 0; i < OrdersPerFile; i++)
            {
                _db.Orders.Add(ShopOrders.New("PP", (_imported * OrdersPerFile) + i));
            }

            _db.SaveChanges();
            Volatile.Write(ref _imported, _imported + 1);
        }
    }
}

/// <summary>The context of the pickers' tablets, one for each thread.</summary>
internal sealed class PickingContext(DbContextOptions<ShopContext> options) : ShopContext(options);

/// <summary>
/// Prints pick lists on threads that live as long as the program. The defect: each thread keeps the context that it got at
/// its first list, which tracks the orders of every list since.
/// </summary>
internal static class PickLists
{
    public static readonly ThreadLocal<PickingContext> Session = new(() => new PickingContext(Options!));

    private static readonly ManualResetEventSlim NextList = new();

    private static int s_printed;

    public static DbContextOptions<ShopContext>? Options { get; set; }

    /// <summary>The threads that have printed their lists and wait for the next.</summary>
    public static int Printed => Volatile.Read(ref s_printed);

    public static void Run(int first, int lists, int ordersPerList)
    {
        int lines = 0;
        for (int list = 0; list < lists; list++)
        {
            foreach (Order order in Session.Value!.Orders.Include(static o => o.Lines).OrderBy(static o => o.Id).Skip(first + (list * ordersPerList)).Take(ordersPerList))
            {
                lines += order.Lines.Count;
            }
        }

        Interlocked.Add(ref s_printed, lines > 0 ? 1 : 0);
        NextList.Wait();
    }
}

/// <summary>Work on orders that has a context of its own and is under way: the traps for a context that tracks too much.</summary>
internal static class OrdersInWork
{
    private static readonly ManualResetEventSlim Answered = new();

    private static int s_shown;
    private static int s_repriced;

    /// <summary>The requests that have loaded their orders and wait for an answer.</summary>
    public static int Shown => Volatile.Read(ref s_shown);

    /// <summary>Whether <see cref="Reprice"/> has changed its orders and saves them.</summary>
    public static bool Repriced => Volatile.Read(ref s_repriced) != 0;

    /// <summary>A request that shows a customer's orders.</summary>
    public static void Show(DbContextOptions<ShopContext> options, int first, int orders)
    {
        using var db = new ShopContext(options);
        Load(db, first, orders, static _ => { });
        Interlocked.Increment(ref s_shown);
        Answered.Wait();
    }

    /// <summary>
    /// Gives a discount on many orders at once and saves them, once <paramref name="save"/> is set. The context looks for
    /// what changed before it opens the connection, so all the while that the save takes it knows.
    /// </summary>
    public static void Reprice(DbContextOptions<ShopContext> options, int orders, ManualResetEventSlim save)
    {
        using var db = new ShopContext(options);
        Load(db, 0, orders, static order => order.Total *= 0.9m);
        db.SavingChanges += (_, _) =>
        {
            db.ChangeTracker.DetectChanges();
            Volatile.Write(ref s_repriced, 1);
            save.Wait();
        };
        db.SaveChanges();
    }

    private static void Load(ShopContext db, int first, int orders, Action<Order> change)
    {
        foreach (Order order in db.Orders.Include(static o => o.Lines).OrderBy(static o => o.Id).Skip(first).Take(orders))
        {
            change(order);
        }
    }
}
