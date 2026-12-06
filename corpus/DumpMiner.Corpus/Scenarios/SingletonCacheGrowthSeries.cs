// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Catalog;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A cache in an instance field of a singleton gains an image for every product shown.</summary>
internal sealed class SingletonCacheGrowthSeries : Series
{
    private const int ProductsPerStep = 2500;

    public override string Name => "singleton-cache-growth";

    public override string Title => "Cache of a singleton grows with every product shown";

    public override string Description =>
        "CatalogService.Instance caches a ProductImage with a 2 KB thumbnail for every product it shows, in the instance " +
        "field _images, and never evicts one. Every step shows 2,500 new products. Unlike static-collection-growth, " +
        "the static root is the singleton and the growth is one field further: CatalogService._images.";

    public override string Problem => "memory-growth";

    public override IReadOnlyList<ExpectedFinding> Grown(JsonObject facts) =>
        [new(Problem, [Subject.Type(Fact(facts, "entryType")), Subject.Field(Fact(facts, "retainedBy"))])];

    public override JsonObject Step(int step)
    {
        for (int i = 0; i < ProductsPerStep; i++)
        {
            CatalogService.Instance.Image(string.Create(CultureInfo.InvariantCulture, $"SKU-{step}-{i:D5}"));
        }

        return new JsonObject
        {
            ["entryType"] = typeof(ProductImage).FullName,
            ["retainedBy"] = "DumpMiner.Corpus.Scenarios.Catalog.CatalogService._images",
            ["root"] = "DumpMiner.Corpus.Scenarios.Catalog.CatalogService.Instance",
            ["entries"] = CatalogService.Instance.CachedImages,
        };
    }
}
