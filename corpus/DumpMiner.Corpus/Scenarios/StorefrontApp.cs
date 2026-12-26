// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using DumpMiner.Corpus.Scenarios.Integrations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DumpMiner.Corpus.Scenarios.Storefront;

/// <summary>
/// The storefront's web API, an ASP.NET Core app with controllers on Kestrel, as its <c>Program.cs</c> would build it:
/// the inventory service it calls through a typed <see cref="HttpClient"/>, and a cache of product pages. The app runs on a
/// thread of its own that blocks in <c>app.Run()</c>, as a real app's main thread does.
/// </summary>
internal sealed class StorefrontApp
{
    private StorefrontApp(WebApplication app, Uri address)
    {
        App = app;
        Address = address;
    }

    public WebApplication App { get; }

    /// <summary>Where Kestrel listens, such as <c>http://127.0.0.1:41234/</c>.</summary>
    public Uri Address { get; }

    /// <summary>
    /// Builds and starts the app, with <paramref name="cache"/> as the options of its memory cache, and has it call
    /// <paramref name="connectionClosed"/> once it has handled that a client closed its connection.
    /// </summary>
    public static StorefrontApp Start(LoopbackHttpServer inventory, Action<MemoryCacheOptions>? cache = null, Action? connectionClosed = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });

        // The scenario's standard output is the generator's channel.
        builder.Logging.Services.RemoveAll<ILoggerProvider>();
        builder.WebHost.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, connections =>
        {
            if (connectionClosed is not null)
            {
                // Registered before the server's own callback, so it runs after that.
                connections.Use(next => connection =>
                {
                    connection.ConnectionClosed.Register(connectionClosed);
                    return next(connection);
                });
            }
        }));
        builder.Services.AddControllers();
        builder.Services.AddHttpClient<InventoryClient>(http => http.BaseAddress = inventory.HeldAddress);
        if (cache is null)
        {
            builder.Services.AddMemoryCache();
        }
        else
        {
            builder.Services.AddMemoryCache(cache);
        }

        builder.Services.AddSingleton<ProductCatalog>();
        builder.Services.AddSingleton<ProductPageCache>();

        WebApplication app = builder.Build();
        app.MapControllers();

        var started = new ManualResetEventSlim();
        app.Lifetime.ApplicationStarted.Register(started.Set);
        ScenarioContext.StartThread("Storefront", app.Run);
        if (!started.Wait(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("The storefront did not start within 30 s.");
        }

        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new StorefrontApp(app, new Uri(address + "/"));
    }
}

/// <summary>Counters the storefront keeps, as its metrics would.</summary>
internal static class StorefrontMetrics
{
    private static int s_inventoryCalls;
    private static int s_pagesRendered;

    /// <summary>Calls to the inventory service that have not returned.</summary>
    public static int InventoryCalls => Volatile.Read(ref s_inventoryCalls);

    public static int PagesRendered => Volatile.Read(ref s_pagesRendered);

    public static void InventoryCallStarted() => Interlocked.Increment(ref s_inventoryCalls);

    public static void InventoryCallEnded() => Interlocked.Decrement(ref s_inventoryCalls);

    public static void PageRendered() => Interlocked.Increment(ref s_pagesRendered);
}

public sealed record StockLevel(string Sku, int Available);

public sealed record OrderAvailability(int OrderId, string Sku, bool InStock);

/// <summary>The inventory service, through the typed client that <c>AddHttpClient</c> registers.</summary>
public sealed class InventoryClient(HttpClient http)
{
    private readonly HttpClient _http = http;

    public async Task<StockLevel> GetStockAsync(string sku)
    {
        StorefrontMetrics.InventoryCallStarted();
        try
        {
            return await _http.GetFromJsonAsync<StockLevel>(string.Create(CultureInfo.InvariantCulture, $"stock/{sku}")).ConfigureAwait(false)
                ?? new StockLevel(sku, 0);
        }
        finally
        {
            StorefrontMetrics.InventoryCallEnded();
        }
    }
}

[ApiController]
public sealed class OrdersController : ControllerBase
{
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(500);

    private readonly InventoryClient _inventory;

    public OrdersController(InventoryClient inventory) => _inventory = inventory;

    /// <summary>The first version of the endpoint, from before the inventory service had an asynchronous client.</summary>
    [HttpGet("api/orders/{id:int}/availability")]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public OrderAvailability GetAvailability(int id)
    {
        string sku = Sku(id);

        // The defect: the request's thread-pool thread blocks until the inventory service answers.
        StockLevel stock = _inventory.GetStockAsync(sku).Result;
        return new OrderAvailability(id, sku, stock.Available > 0);
    }

    /// <summary>The second version, which awaits the inventory service: a request in flight holds no thread.</summary>
    [HttpGet("api/v2/orders/{id:int}/availability")]
    public async Task<OrderAvailability> GetAvailabilityAsync(int id)
    {
        string sku = Sku(id);
        StockLevel stock = await _inventory.GetStockAsync(sku).ConfigureAwait(false);
        return new OrderAvailability(id, sku, stock.Available > 0);
    }

    /// <summary>Tells a customer, as long as they look, where their order is.</summary>
    // The defect: the loop does not look at HttpContext.RequestAborted, so it goes on when the customer has left.
    [HttpGet("api/orders/{id:int}/progress")]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task FollowProgressAsync(int id)
    {
        Response.ContentType = "text/event-stream";
        while (true)
        {
            await Response.WriteAsync(string.Create(CultureInfo.InvariantCulture, $"data: order {id} is packed\n\n")).ConfigureAwait(false);
            await Response.Body.FlushAsync().ConfigureAwait(false);
            await Task.Delay(ProgressInterval).ConfigureAwait(false);
        }
    }

    /// <summary>The second version, which ends when the customer leaves.</summary>
    [HttpGet("api/v2/orders/{id:int}/progress")]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task FollowProgressUntilLeftAsync(int id)
    {
        Response.ContentType = "text/event-stream";
        while (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            await Response.WriteAsync(string.Create(CultureInfo.InvariantCulture, $"data: order {id} is packed\n\n")).ConfigureAwait(false);
            await Response.Body.FlushAsync().ConfigureAwait(false);
            await Task.Delay(ProgressInterval, HttpContext.RequestAborted).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static string Sku(int orderId) => string.Create(CultureInfo.InvariantCulture, $"SKU-{orderId % 500:D4}");
}

[ApiController]
public sealed class ProductsController : ControllerBase
{
    private readonly ProductPageCache _pages;

    public ProductsController(ProductPageCache pages) => _pages = pages;

    [HttpGet("products/{id:int}")]
    public ContentResult GetPage(int id) =>
        Content(_pages.GetPage(id, CultureInfo.CurrentCulture.Name, Request.QueryString.Value ?? string.Empty).Html, "text/html", Encoding.UTF8);
}

public sealed record Product(int Id, string Name, string Description, decimal Price);

/// <summary>The rendered HTML of a product's page.</summary>
public sealed record ProductPage(int ProductId, string Html, DateTimeOffset RenderedAt);

/// <summary>The products the storefront sells.</summary>
public sealed class ProductCatalog
{
    public const int Products = 400;

    private readonly Product[] _products =
    [
        .. Enumerable.Range(1, Products).Select(id => new Product(
            id,
            string.Create(CultureInfo.InvariantCulture, $"Product {id}"),
            string.Create(CultureInfo.InvariantCulture, $"Everything a customer needs to know about product {id}, its materials, sizes and care. ") + new string('.', 600),
            9.99m + id)),
    ];

    public Product Find(int id) => _products[(id - 1) % Products];
}

/// <summary>Caches the rendered page of a product, keyed by everything that changes the page: the product, the culture and the query string.</summary>
public sealed class ProductPageCache
{
    private readonly IMemoryCache _cache;
    private readonly ProductCatalog _catalog;
    private readonly long? _sizeLimit;

    public ProductPageCache(IMemoryCache cache, ProductCatalog catalog, Microsoft.Extensions.Options.IOptions<MemoryCacheOptions> options)
    {
        _cache = cache;
        _catalog = catalog;
        _sizeLimit = options.Value.SizeLimit;
    }

    public ProductPage GetPage(int productId, string culture, string query) =>
        _cache.GetOrCreate(string.Create(CultureInfo.InvariantCulture, $"page:{productId}:{culture}:{query}"), entry =>
        {
            entry.SlidingExpiration = TimeSpan.FromMinutes(30);
            if (_sizeLimit is not null)
            {
                entry.Size = 1;
            }

            return Render(_catalog.Find(productId), query);
        })!;

    // Tracking parameters, such as utm_source or a session's click ID, change the query string but not the page.
    private static ProductPage Render(Product product, string query)
    {
        StorefrontMetrics.PageRendered();
        var html = new StringBuilder(3 * 1024);
        html.Append("<html><head><title>").Append(product.Name).Append("</title></head><body><h1>").Append(product.Name).Append("</h1>");
        for (int section = 0; section < 3; section++)
        {
            html.Append("<section><p>").Append(product.Description).Append("</p></section>");
        }

        html.Append("<p class=\"price\">").Append(product.Price.ToString(CultureInfo.InvariantCulture)).Append("</p>");
        html.Append("<a href=\"/cart/add/").Append(product.Id.ToString(CultureInfo.InvariantCulture)).Append(query).Append("\">Add to cart</a></body></html>");
        return new ProductPage(product.Id, html.ToString(), DateTimeOffset.UtcNow);
    }
}

/// <summary>The storefront's customers: requests from outside the process, sent over one shared client.</summary>
internal static class Shoppers
{
    // The requests that wait for an answer stay in flight until the process ends.
    private static readonly List<Task> Pending = [];
    private static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Sends <paramref name="count"/> requests, built by <paramref name="path"/>, and does not wait for their answers.</summary>
    public static void Send(Uri site, int count, Func<int, string> path)
    {
        lock (Pending)
        {
            Pending.AddRange(Enumerable.Range(1, count).Select(i => Client.GetAsync(new Uri(site, path(i)))));
        }
    }

    /// <summary>Sends <paramref name="count"/> requests whose answers have no end, reads the first bytes of each, and keeps them or leaves.</summary>
    public static void Follow(Uri site, int count, Func<int, string> path, bool leave)
    {
        HttpResponseMessage[] answers = Task.WhenAll(Enumerable.Range(1, count).Select(i => Client.GetAsync(new Uri(site, path(i)), HttpCompletionOption.ResponseHeadersRead))).GetAwaiter().GetResult();
        foreach (HttpResponseMessage answer in answers)
        {
            if (leave)
            {
                answer.Dispose();
            }
            else
            {
                lock (Pending)
                {
                    Pending.Add(answer.Content.CopyToAsync(Stream.Null));
                }
            }
        }
    }

    /// <summary>Sends <paramref name="count"/> requests, <paramref name="concurrency"/> at a time, and waits until every answer has arrived.</summary>
    public static void Browse(Uri site, int count, int concurrency, Func<int, string> path)
    {
        int next = 0;
        Task.WaitAll([.. Enumerable.Range(0, concurrency).Select(_ => Task.Run(async () =>
        {
            for (int i = Interlocked.Increment(ref next); i <= count; i = Interlocked.Increment(ref next))
            {
                using HttpResponseMessage response = await Client.GetAsync(new Uri(site, path(i))).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }))]);
    }
}
