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
internal sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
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
        var placed = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 1; i <= orders; i++)
        {
            var order = new Order
            {
                Number = string.Create(CultureInfo.InvariantCulture, $"MP-2026-{i:D7}"),
                CustomerEmail = string.Create(CultureInfo.InvariantCulture, $"buyer{i % 9_000:D4}@example.com"),
                ShipTo = string.Create(CultureInfo.InvariantCulture, $"{i % 400 + 1} Canal Road, Unit {i % 37 + 1}, Utrecht"),
                PlacedAt = placed.AddSeconds(i),
                Total = 59.97m + (i % 100),
            };
            for (int line = 0; line < ShopDatabase.LinesPerOrder; line++)
            {
                order.Lines.Add(new OrderLine { Sku = string.Create(CultureInfo.InvariantCulture, $"SKU-{(i + line) % 500:D4}"), Quantity = line + 1, UnitPrice = 19.99m });
            }

            db.Orders.Add(order);
        }

        // A transaction of its own, so a failed import saves nothing: Microsoft.Data.Sqlite begins it with BEGIN IMMEDIATE,
        // which waits for the database's write lock before SaveChanges builds a single command.
        Volatile.Write(ref s_saving, 1);
        using IDbContextTransaction transaction = db.Database.BeginTransaction();
        db.SaveChanges();
        transaction.Commit();
    }
}
