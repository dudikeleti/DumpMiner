// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.Caching;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Maps;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>A map service that caches in <c>System.Runtime.Caching</c>, whose entries stay until they expire, if they do.</summary>
internal sealed class RuntimeCacheScenario : Scenario
{
    /// <summary>Entries with the default policy, which never expire.</summary>
    public static readonly RuntimeCacheScenario Lasting = new(
        "runtime-caching-no-expiration",
        "Caches of System.Runtime.Caching keep the entries of every old edition",
        $"A map service caches the {Columns * Rows} squares it draws in MemoryCache.Default, and the names of the places on them in a " +
        $"cache of its own, LabelStore._labels, which has a cacheMemoryLimitMegabytes of {LabelStore.LimitMegabytes}. The keys include the edition of the map's data, " +
        $"and the entries have the default policy, so those of {Editions - 1} old editions stay with those of the current one. The limit does not " +
        "help: on .NET the cache cannot measure what it takes.",
        isTrap: false,
        static () => new CacheItemPolicy());

    /// <summary>The same entries with a sliding expiration.</summary>
    public static readonly RuntimeCacheScenario Expiring = new(
        "runtime-caching-expiring",
        "Trap: the entries of large caches of System.Runtime.Caching expire",
        "The map service of runtime-caching-no-expiration gives each entry a sliding expiration of 20 minutes, so what nobody asks " +
        "for leaves the caches. They are as large, just after the squares were drawn, but neither memory growth nor a leak is a " +
        "correct finding.",
        isTrap: true,
        static () => new CacheItemPolicy { SlidingExpiration = TimeSpan.FromMinutes(20) });

    private const int Editions = 12;
    private const int Columns = 32;
    private const int Rows = 20;

    private readonly bool _isTrap;
    private readonly Func<CacheItemPolicy> _policy;

    private RuntimeCacheScenario(string name, string title, string description, bool isTrap, Func<CacheItemPolicy> policy)
    {
        Name = name;
        Title = title;
        Description = description;
        _isTrap = isTrap;
        _policy = policy;
    }

    public override string Name { get; }

    public override string Title { get; }

    public override string Description { get; }

    public override string Problem => _isTrap ? "none" : "memory-growth";

    public override IReadOnlyList<string> TrapFor => _isTrap ? ["memory-growth", "memory-leak"] : [];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => _isTrap
        ? []
        : [.. facts["caches"]!.AsArray().Select(c => new ExpectedFinding(Problem, [Subject.Field(c!["heldBy"]!.GetValue<string>()), Subject.Type(c["valueType"]!.GetValue<string>())]))];

    public override JsonObject Arrange(ScenarioContext context)
    {
        MapService.Tiles = new TileServer(_policy);
        MapService.Labels = new LabelStore(_policy);
        for (int edition = 1; edition <= Editions; edition++)
        {
            for (int column = 0; column < Columns; column++)
            {
                for (int row = 0; row < Rows; row++)
                {
                    MapService.Tiles.Get(edition, column, row);
                    MapService.Labels.Get(edition, column, row);
                }
            }
        }

        // The cache looks at what it takes every second, once a full collection has run.
        GC.Collect();
        Thread.Sleep(TimeSpan.FromSeconds(3));
        GC.Collect();
        return new JsonObject
        {
            ["expire"] = _isTrap,

            // What holds the entries: a GC handle holds each store, and the cache holds only the handles.
            ["heldByHandles"] = "System.Runtime.Caching.MemoryCacheStore",
            ["caches"] = new JsonArray(
                Cache($"{typeof(MemoryCache).FullName}.s_defaultCache", typeof(MapTile), MemoryCache.Default.GetCount(), limitMegabytes: 0),
                Cache($"{typeof(LabelStore).FullName}._labels", typeof(TileLabels), MapService.Labels.Count, LabelStore.LimitMegabytes)),
        };
    }

    private static JsonObject Cache(string heldBy, Type valueType, long entries, int limitMegabytes) => new()
    {
        ["heldBy"] = heldBy,
        ["valueType"] = valueType.FullName,
        ["entries"] = entries,
        ["editionsTimesTiles"] = Editions * Columns * Rows,
        ["limitMegabytes"] = limitMegabytes,
    };
}
