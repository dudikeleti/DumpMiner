// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Specialized;
using System.Globalization;
using System.Runtime.Caching;

namespace DumpMiner.Corpus.Scenarios.Maps;

/// <summary>A drawn square of the map.</summary>
internal sealed class MapTile(int column, int row, byte[] image)
{
    public const int ImageSize = 6 * 1024;

    public int Column { get; } = column;

    public int Row { get; } = row;

    public byte[] Image { get; } = image;
}

/// <summary>The names of the places on a square of the map.</summary>
internal sealed class TileLabels(string[] names)
{
    public string[] Names { get; } = names;
}

/// <summary>
/// Draws the map's squares and keeps them in the cache of the process. A new edition of the map's data has new keys, so the
/// squares of the editions before are never asked for again.
/// </summary>
internal sealed class TileServer(Func<CacheItemPolicy> policy)
{
    public MapTile Get(int edition, int column, int row)
    {
        string key = string.Create(CultureInfo.InvariantCulture, $"tile/{edition}/{column}/{row}");
        if (MemoryCache.Default.Get(key) is MapTile known)
        {
            return known;
        }

        var tile = new MapTile(column, row, new byte[MapTile.ImageSize]);
        MemoryCache.Default.Set(key, tile, policy());
        return tile;
    }
}

/// <summary>
/// Keeps the names of places in a cache of its own, with a limit of <see cref="LimitMegabytes"/> MB. On .NET that limit has no
/// effect: the cache cannot measure what it takes there.
/// </summary>
internal sealed class LabelStore(Func<CacheItemPolicy> policy)
{
    public const int LimitMegabytes = 8;
    public const int NamesOfTile = 40;

    private readonly MemoryCache _labels = new(
        "Labels",
        new NameValueCollection
        {
            ["cacheMemoryLimitMegabytes"] = LimitMegabytes.ToString(CultureInfo.InvariantCulture),
            ["pollingInterval"] = "00:00:01",

            // By default the cache drops a tenth of its entries when other programs use 95% of the machine's memory. In a
            // container that counts cached files as memory in use it can still do so, since it can then read over 100%.
            ["physicalMemoryLimitPercentage"] = "100",
        });

    public long Count => _labels.GetCount();

    public TileLabels Get(int edition, int column, int row)
    {
        string key = string.Create(CultureInfo.InvariantCulture, $"labels/{edition}/{column}/{row}");
        if (_labels.Get(key) is TileLabels known)
        {
            return known;
        }

        var labels = new TileLabels([.. Enumerable.Range(0, NamesOfTile).Select(i => string.Create(CultureInfo.InvariantCulture, $"Place {column}-{row}-{i}, edition {edition}"))]);
        _labels.Set(key, labels, policy());
        return labels;
    }
}

/// <summary>The program's map service.</summary>
internal static class MapService
{
    public static TileServer? Tiles { get; set; }

    public static LabelStore? Labels { get; set; }
}
