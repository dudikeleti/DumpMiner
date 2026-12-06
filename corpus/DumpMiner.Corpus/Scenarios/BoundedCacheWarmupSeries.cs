// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Thumbnails;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap: a bounded cache fills up between the first two dumps, then stays full.</summary>
internal sealed class BoundedCacheWarmupSeries : Series
{
    private const int ThumbnailBytes = 256 * 1024;
    private static readonly int[] AddedPerStep = [ThumbnailCache.Capacity / 2, ThumbnailCache.Capacity, ThumbnailCache.Capacity * 2];

    public override string Name => "bounded-cache-warmup";

    public override string Title => "Bounded cache warms up, then stops growing (trap)";

    public override string Description =>
        "ThumbnailCache keeps the 40 most recent 256 KiB thumbnails. The first step adds 20, so the cache is half full; " +
        "the second adds 40 and fills it; the third adds 80, all of which replace older ones. The cache grows by 5 MiB " +
        "between the first two dumps and not at all after that: warm-up, not growth. A diff of only the first and the " +
        "last dump cannot tell the two apart.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Grown(JsonObject facts) => [];

    public override JsonObject Step(int step)
    {
        for (int i = 0; i < AddedPerStep[step - 1]; i++)
        {
            ThumbnailCache.Add(new byte[ThumbnailBytes]);
        }

        // Collect the evicted thumbnails so the dump holds exactly what the cache keeps.
        GC.Collect();
        return new JsonObject
        {
            ["arrayType"] = "System.Byte[]",
            ["arrayBytes"] = ThumbnailBytes,
            ["capacity"] = ThumbnailCache.Capacity,
            ["added"] = AddedPerStep[..step].Sum(),
            ["cached"] = ThumbnailCache.Count,
            ["evicted"] = ThumbnailCache.Evicted,
            ["retainedBy"] = "DumpMiner.Corpus.Scenarios.Thumbnails.ThumbnailCache.Recent",
        };
    }
}
