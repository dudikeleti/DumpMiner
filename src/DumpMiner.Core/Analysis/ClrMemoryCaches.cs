// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>What a <c>MemoryCache</c> holds and what limits it.</summary>
/// <param name="SizeLimit">The <c>SizeLimit</c> of its options; null when none is set, so only expiration removes entries.</param>
/// <param name="Entries">How many entries it holds; null when its storage could not be read.</param>
/// <param name="ValueType">The most common type among the values of the entries read; null when none could be read.</param>
internal readonly record struct MemoryCacheState(long? SizeLimit, long? Entries, string? ValueType);

/// <summary>
/// Reads <c>Microsoft.Extensions.Caching.Memory.MemoryCache</c>, the <c>IMemoryCache</c> of <c>AddMemoryCache</c>. It
/// keeps its entries in concurrent dictionaries, one for string keys and one for other keys since .NET 8, and one for all
/// keys before; each entry, a <c>CacheEntry</c>, holds the cached value. Its options' <c>SizeLimit</c> is the only bound
/// on how many entries it keeps: without one, an entry leaves only when it expires or is removed.
/// </summary>
internal static class ClrMemoryCaches
{
    public const string MemoryCacheType = "Microsoft.Extensions.Caching.Memory.MemoryCache";

    /// <summary>Reads a cache; null when its options cannot be read, so whether it has a size limit is unknown.</summary>
    /// <param name="cache">The <c>MemoryCache</c>.</param>
    /// <param name="sample">At most this many values are read for <see cref="MemoryCacheState.ValueType"/>.</param>
    public static MemoryCacheState? Read(ClrObject cache, int sample)
    {
        if (!cache.TryReadObjectField("_options", out ClrObject options) || !options.IsValid || !TryReadSizeLimit(options, out long? limit))
        {
            return null;
        }

        // Since .NET 7 the entries are in a state object that a Clear replaces; before, in the cache itself.
        ClrObject state = cache.TryReadObjectField("_coherentState", out ClrObject coherent) && coherent.IsValid ? coherent : cache;
        List<ClrObject> dictionaries = [];
        foreach (string field in (ReadOnlySpan<string>)["_stringEntries", "_nonStringEntries", "_entries"])
        {
            if (state.TryReadObjectField(field, out ClrObject dictionary) && dictionary.IsValid)
            {
                dictionaries.Add(dictionary);
            }
        }

        long? entries = dictionaries.Count == 0 ? null : 0;
        foreach (ClrObject dictionary in dictionaries)
        {
            entries = ConcurrentCount(dictionary) is { } count ? entries + count : null;
        }

        Dictionary<string, int> types = new(StringComparer.Ordinal);
        int read = 0;
        foreach (ClrObject dictionary in dictionaries)
        {
            foreach (ClrObject entry in ConcurrentValues(dictionary, sample - read))
            {
                read++;
                if (entry.TryReadObjectField("_value", out ClrObject value) && value is { IsValid: true, Type.DisplayName: { } type })
                {
                    types[type] = types.GetValueOrDefault(type) + 1;
                }
            }
        }

        string? valueType = types.Count == 0 ? null : types.MaxBy(static t => t.Value).Key;
        return new MemoryCacheState(limit, entries, valueType);
    }

    // The options' SizeLimit: a long that is negative when not set since .NET 8, a nullable long before. False when unreadable.
    private static bool TryReadSizeLimit(ClrObject options, out long? limit)
    {
        limit = null;
        if (options.Type?.GetFieldByName("_sizeLimit") is not { } field)
        {
            return false;
        }

        if (field.ElementType == ClrElementType.Int64)
        {
            long set = field.Read<long>(options.Address, interior: false);
            limit = set < 0 ? null : set;
            return true;
        }

        if (field is { ElementType: ClrElementType.Struct, Type: { } nullable }
            && nullable.GetFieldByName("hasValue") is { } hasValue && nullable.GetFieldByName("value") is { } value)
        {
            ulong address = field.GetAddress(options.Address);
            limit = hasValue.Read<bool>(address, interior: true) ? value.Read<long>(address, interior: true) : null;
            return true;
        }

        return false;
    }

    // A ConcurrentDictionary counts its items per lock: .NET names the fields with an underscore, .NET Framework with m_.
    private static long? ConcurrentCount(ClrObject dictionary)
    {
        if (Field(dictionary, "_tables", "m_tables") is not { } tables || Field(tables, "_countPerLock", "m_countPerLock") is not { IsArray: true } counts)
        {
            return null;
        }

        ClrArray array = counts.AsArray();
        long total = 0;
        for (int i = 0; i < array.Length; i++)
        {
            total += array.GetValue<int>(i);
        }

        return total;
    }

    // The values of a ConcurrentDictionary, up to max: its buckets are structs that wrap a node on .NET, nodes on .NET Framework.
    private static IEnumerable<ClrObject> ConcurrentValues(ClrObject dictionary, int max)
    {
        if (max <= 0 || Field(dictionary, "_tables", "m_tables") is not { } tables || Field(tables, "_buckets", "m_buckets") is not { IsArray: true } buckets)
        {
            yield break;
        }

        ClrArray array = buckets.AsArray();
        bool wrapped = array.Type.ComponentType is { IsValueType: true };
        int read = 0;
        for (int i = 0; i < array.Length && read < max; i++)
        {
            ClrObject node = wrapped ? array.ObjectIn(i, "_node") : array.GetObjectValue(i);
            for (int depth = 0; node.IsValid && depth < 1_000 && read < max; depth++)
            {
                if (Field(node, "_value", "m_value") is { } value)
                {
                    read++;
                    yield return value;
                }

                node = Field(node, "_next", "m_next") ?? default;
            }
        }
    }

    private static ClrObject? Field(ClrObject obj, string name, string frameworkName) =>
        (obj.TryReadObjectField(name, out ClrObject value) || obj.TryReadObjectField(frameworkName, out value)) && value.IsValid ? value : null;
}
