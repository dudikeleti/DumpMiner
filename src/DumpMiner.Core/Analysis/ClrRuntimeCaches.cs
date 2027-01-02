// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>What a <c>System.Runtime.Caching.MemoryCache</c> holds, and what takes entries out of it.</summary>
/// <param name="Cache">The <c>MemoryCache</c>.</param>
/// <param name="Stores">Its stores, one for each processor, which hold the entries. A GC handle holds each store; the cache does not.</param>
/// <param name="Entries">How many entries the stores hold.</param>
/// <param name="EntriesRead">How many of them were read.</param>
/// <param name="Lasting">How many of those read never expire, and depend on nothing whose change would remove them.</param>
/// <param name="ValueType">The most common type among the values of the entries read; null when none could be read.</param>
/// <param name="MemoryLimitMegabytes">The <c>cacheMemoryLimitMegabytes</c> that code or configuration set; 0 when none did.</param>
/// <param name="KeepsMemoryLimit">
/// Whether the cache trims itself to that limit. Only .NET Framework can tell what a cache takes; on .NET the cache takes
/// itself for empty, so the limit has no effect.
/// </param>
internal sealed record RuntimeCache(
    ClrObject Cache,
    IReadOnlyList<ClrObject> Stores,
    long Entries,
    long EntriesRead,
    long Lasting,
    string? ValueType,
    int MemoryLimitMegabytes,
    bool KeepsMemoryLimit);

/// <summary>
/// Reads <c>System.Runtime.Caching.MemoryCache</c>, whose best-known instance is <c>MemoryCache.Default</c>. Each of its
/// stores keeps a part of the entries in a <c>Hashtable</c>. An entry leaves when its absolute or sliding expiration is
/// over, when something it depends on changes, or when the machine is nearly out of memory.
/// </summary>
internal static class ClrRuntimeCaches
{
    public const string CacheType = "System.Runtime.Caching.MemoryCache";
    public const string StoreType = "System.Runtime.Caching.MemoryCacheStore";

    // DateTime keeps its kind in the top two bits.
    private const ulong TicksMask = 0x3FFF_FFFF_FFFF_FFFF;

    /// <summary>Reads the caches that own <paramref name="stores"/>.</summary>
    /// <param name="stores">Objects of type <see cref="StoreType"/>.</param>
    /// <param name="sample">At most this many entries of each cache are read.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    public static List<RuntimeCache> Read(IEnumerable<ClrObject> stores, int sample, CancellationToken cancellationToken) =>
    [
        .. stores
            .Select(static s => (Store: s, Cache: s.TryReadObjectField("_cache", out ClrObject cache) ? cache : default))
            .Where(static s => s.Cache.IsValid)
            .GroupBy(static s => s.Cache.Address)
            .Select(g => Read(g.First().Cache, [.. g.Select(static s => s.Store)], sample, cancellationToken)),
    ];

    private static RuntimeCache Read(ClrObject cache, IReadOnlyList<ClrObject> stores, int sample, CancellationToken cancellationToken)
    {
        long entries = 0;
        long read = 0;
        long lasting = 0;
        Dictionary<string, int> types = new(StringComparer.Ordinal);
        foreach (ClrObject store in stores)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!store.TryReadObjectField("_entries", out ClrObject table) || !table.IsValid)
            {
                continue;
            }

            entries += Count(table);
            foreach (ClrObject entry in Values(table, sample - read))
            {
                read++;
                lasting += NeverExpires(entry) ? 1 : 0;
                if (entry.TryReadObjectField("_value", out ClrObject value) && value is { IsValid: true, Type.DisplayName: { } type })
                {
                    types[type] = types.GetValueOrDefault(type) + 1;
                }
            }
        }

        int limit = cache.TryReadObjectField("_stats", out ClrObject statistics) && statistics.IsValid
            && statistics.Type?.GetFieldByName("_configCacheMemoryLimitMegabytes") is { ElementType: ClrElementType.Int32 } field
            ? field.Read<int>(statistics.Address, interior: false)
            : 0;
        return new RuntimeCache(
            cache,
            stores,
            entries,
            read,
            lasting,
            types.Count == 0 ? null : types.MaxBy(static t => t.Value).Key,
            limit,
            cache.Type?.Heap.Runtime.ClrInfo.Flavor == ClrFlavor.Desktop);
    }

    // Without an absolute expiration an entry has the last DateTime there is; a sliding one sets the absolute one too. A
    // change monitor, such as one of a file, is a dependency.
    private static bool NeverExpires(ClrObject entry)
    {
        if (entry.Type?.GetFieldByName("_utcAbsExp") is not { } field
            || !entry.Type.Heap.Runtime.DataTarget.DataReader.Read(field.GetAddress(entry.Address), out ulong expiration)
            || (expiration & TicksMask) != (ulong)DateTime.MaxValue.Ticks)
        {
            return false;
        }

        return !(entry.TryReadObjectField("_fields", out ClrObject fields) && fields.IsValid
            && fields.TryReadObjectField("_dependencies", out ClrObject dependencies) && dependencies.IsValid);
    }

    // .NET names a Hashtable's fields with an underscore, .NET Framework without.
    private static int Count(ClrObject table) =>
        (table.Type?.GetFieldByName("_count") ?? table.Type?.GetFieldByName("count")) is { ElementType: ClrElementType.Int32 } field
            ? field.Read<int>(table.Address, interior: false)
            : 0;

    private static IEnumerable<ClrObject> Values(ClrObject table, long max)
    {
        if (!(table.TryReadObjectField("_buckets", out ClrObject buckets) || table.TryReadObjectField("buckets", out buckets)) || buckets is not { IsValid: true, IsArray: true })
        {
            yield break;
        }

        ClrArray array = buckets.AsArray();
        for (int i = 0; i < array.Length && max > 0; i++)
        {
            if (array.ObjectIn(i, "val") is { IsValid: true, Type: not null } value)
            {
                max--;
                yield return value;
            }
        }
    }
}
