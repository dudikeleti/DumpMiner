// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Integrations;
using DumpMiner.Corpus.Scenarios.Storefront;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>An ASP.NET Core app caches a page for every distinct query string in its <see cref="IMemoryCache"/>.</summary>
internal sealed class MemoryCacheScenario : Scenario
{
    private const int Requests = 12_000;
    private const int Concurrency = 8;

    // In entries: each page has a size of 1.
    private const int SizeLimit = 6_000;

    private readonly bool _limited;

    private MemoryCacheScenario(string name, string title, string description, bool limited)
    {
        Name = name;
        Title = title;
        Description = description;
        _limited = limited;
    }

    public static MemoryCacheScenario Unbounded { get; } = new(
        "memory-cache-unbounded",
        "An ASP.NET Core app's IMemoryCache, without a size limit, keeps a page for every query string",
        "The storefront registers its cache with AddMemoryCache(), without a size limit, and ProductPageCache caches the " +
        "rendered page of a product for 30 minutes, keyed by the product, the culture and the query string. Shoppers " +
        "arrive from campaigns whose links carry a click ID of their own, so each of 12,000 requests for 400 products " +
        "adds a page of about 5 KB: the cache, which ProductPageCache._cache holds, grows with every visit.",
        limited: false);

    public static MemoryCacheScenario Limited { get; } = new(
        "memory-cache-size-limit",
        "An ASP.NET Core app's IMemoryCache is full at its size limit (trap)",
        "The storefront of memory-cache-unbounded registers its cache with a SizeLimit of 6,000 and gives each page a " +
        "size of 1. The same 12,000 requests fill the cache, which then refuses pages and compacts itself, so it holds " +
        "no more than 6,000 pages: a large cache that has stopped growing, so neither memory growth nor a leak is a " +
        "correct finding.",
        limited: true);

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _limited ? "none" : "memory-growth";

    public override IReadOnlyList<string> TrapFor => _limited ? ["memory-growth", "memory-leak"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        _limited ? [] : [new(Problem, [Subject.Field(facts["heldBy"]!.GetValue<string>()), Subject.Type(facts["valueType"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        StorefrontApp storefront = StorefrontApp.Start(LoopbackHttpServer.Start(), _limited ? options => options.SizeLimit = SizeLimit : null);
        Shoppers.Browse(
            storefront.Address,
            Requests,
            Concurrency,
            i => string.Create(CultureInfo.InvariantCulture, $"products/{i % ProductCatalog.Products + 1}?utm_source=newsletter&utm_campaign=winter&gclid={i:x8}"));

        var cache = (MemoryCache)storefront.App.Services.GetRequiredService<IMemoryCache>();
        if (_limited)
        {
            // A page that does not fit starts a compaction on the thread pool.
            ScenarioContext.WaitUntil(() => cache.Count <= SizeLimit, "the cache has compacted");
            Thread.Sleep(500);
        }

        // Each compaction of the cache lists its entries in arrays of 98 and 196 KB, which die at once. How many fill the large
        // object heap depends on when collections ran, so close the holes they leave.
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect();
        var facts = new JsonObject
        {
            ["cacheType"] = typeof(MemoryCache).FullName,
            ["heldBy"] = "DumpMiner.Corpus.Scenarios.Storefront.ProductPageCache._cache",

            // The cache is the app's IMemoryCache singleton, which the root scope also keeps, to dispose it with the app: the
            // field is not its only holder.
            ["alsoHeldBy"] = "Microsoft.Extensions.DependencyInjection.ServiceLookup.ServiceProviderEngineScope",
            ["valueType"] = typeof(ProductPage).FullName,
            ["requests"] = Requests,
            ["pagesRendered"] = StorefrontMetrics.PagesRendered,
            ["entries"] = cache.Count,
        };
        if (_limited)
        {
            facts["sizeLimit"] = SizeLimit;
        }

        return facts;
    }
}
