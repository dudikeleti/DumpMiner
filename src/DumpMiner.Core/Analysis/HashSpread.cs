// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>How the keys of a hash table spread over hash codes, from the codes that the table keeps with its entries.</summary>
/// <param name="Keys">How many keys were read: all of the table's, up to <see cref="MaxKeys"/>.</param>
/// <param name="HashCodes">How many different hash codes they have.</param>
/// <param name="Sharing">How many of the keys have the same hash code as a key, itself included, on average over the keys.</param>
/// <param name="LacksKeys">Whether keys that a damaged dump lost were left out.</param>
internal readonly record struct HashSpread(int Keys, int HashCodes, double Sharing, bool LacksKeys = false)
{
    /// <summary>The keys that are read of one table.</summary>
    internal const int MaxKeys = 1 << 20;

    // A table whose first keys mostly have a hash code of their own is healthy, so the rest is not read.
    private const int FirstKeys = 1 << 14;

    private const int BufferBytes = 1 << 16;

    /// <summary>The name of the concurrent dictionary's type, without its type arguments.</summary>
    internal const string ConcurrentDictionary = "System.Collections.Concurrent.ConcurrentDictionary";

    /// <summary>
    /// Reads a <c>Dictionary</c>, a <c>HashSet</c> or a <c>ConcurrentDictionary</c> of .NET; null for any other object, for
    /// .NET Framework's, which name their fields differently, and for one whose memory the dump lacks.
    /// </summary>
    public static HashSpread? Read(ClrObject table, CancellationToken cancellationToken)
    {
        Dictionary<uint, int> codes = [];
        int keys = 0;
        int lost = 0;
        foreach (uint? read in Codes(table))
        {
            if (read is not { } code)
            {
                lost++;
                continue;
            }

            CollectionsMarshal.GetValueRefOrAddDefault(codes, code, out _)++;
            if (++keys == MaxKeys)
            {
                break;
            }

            if (keys == FirstKeys && codes.Count > keys / 2)
            {
                break;
            }

            if (keys % FirstKeys == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        // One key can be a zero with a hash code of zero, in an entry that is all zeros.
        return keys + lost == 0 ? null : Of(codes.Values, keys) with { LacksKeys = lost > 1 };
    }

    /// <summary>The spread of <paramref name="keys"/> keys, given how many of them have each hash code.</summary>
    internal static HashSpread Of(IReadOnlyCollection<int> perCode, int keys) =>
        new(keys, perCode.Count, perCode.Sum(static n => (double)n * n) / Math.Max(1, keys));

    // The hash code of each key; null for one whose place reads as zeros, as where a damaged dump lost it.
    private static IEnumerable<uint?> Codes(ClrObject table) => table.Type?.DisplayName switch
    {
        { } name when name.StartsWith($"{ConcurrentDictionary}<", StringComparison.Ordinal) => CodesOfNodes(table),
        not null when ClrCollections.Layout(table.Type) is { Kind: CollectionKind.Dictionary or CollectionKind.HashSet } layout => CodesOfEntries(table, layout),
        _ => [],
    };

    // Entries are structs side by side in an array. A place that a removed key left has a Next below -1, the end of a chain.
    private static IEnumerable<uint?> CodesOfEntries(ClrObject table, CollectionLayout layout)
    {
        if (layout.Storage.ReadObject(table.Address, interior: false) is not { IsValid: true, Type: { IsArray: true, ComponentSize: > 0 and var size, ComponentType: { } entry } } entries
            || Offset(entry, "hashCode", "HashCode") is not { } code || Offset(entry, "next", "Next") is not { } next)
        {
            yield break;
        }

        int used = Math.Min(layout.Count.Read<int>(table.Address, interior: false), entries.AsArray().Length);
        foreach (ReadOnlyMemory<byte> element in Elements(entries, size, used))
        {
            if (MemoryMarshal.Read<int>(element.Span[next..]) >= -1)
            {
                yield return element.Span.ContainsAnyExcept((byte)0) ? MemoryMarshal.Read<uint>(element.Span[code..]) : null;
            }
        }
    }

    // Each bucket refers to the first node of a chain.
    private static IEnumerable<uint?> CodesOfNodes(ClrObject table)
    {
        if (!table.TryReadObjectField("_tables", out ClrObject tables) || !tables.IsValid || !tables.TryReadObjectField("_buckets", out ClrObject buckets)
            || buckets is not { IsValid: true, Type: { IsArray: true, ComponentSize: var size } } || size != buckets.Type.Heap.Runtime.DataTarget.DataReader.PointerSize)
        {
            yield break;
        }

        ClrHeap heap = buckets.Type.Heap;
        IDataReader memory = heap.Runtime.DataTarget.DataReader;
        ClrInstanceField? code = null;
        ClrInstanceField? next = null;
        foreach (ReadOnlyMemory<byte> bucket in Elements(buckets, size, buckets.AsArray().Length))
        {
            ulong node = size == sizeof(ulong) ? MemoryMarshal.Read<ulong>(bucket.Span) : MemoryMarshal.Read<uint>(bucket.Span);

            // A damaged chain could go round for ever.
            for (int links = 0; node != 0 && links <= MaxKeys; links++)
            {
                if (code is null)
                {
                    ClrType? type = heap.GetObjectType(node);
                    (code, next) = (type?.GetFieldByName("_hashcode"), type?.GetFieldByName("_next"));
                    if (code is null || next is null)
                    {
                        yield break;
                    }
                }

                if (!memory.Read(code.GetAddress(node), out uint value))
                {
                    break;
                }

                if (!memory.ReadPointer(node, out ulong methodTable) || methodTable == 0)
                {
                    yield return null;
                    break;
                }

                yield return value;
                node = memory.ReadPointer(next!.GetAddress(node), out ulong following) ? following : 0;
            }
        }
    }

    private static int? Offset(ClrType entry, params ReadOnlySpan<string> names)
    {
        foreach (string name in names)
        {
            if (entry.GetFieldByName(name) is { Offset: >= 0 and var offset })
            {
                return offset;
            }
        }

        return null;
    }

    // The bytes of each of the array's first elements, one after the other; none past a part that the dump lacks.
    private static IEnumerable<ReadOnlyMemory<byte>> Elements(ClrObject array, int size, int count)
    {
        ClrType type = array.Type!;
        IDataReader memory = type.Heap.Runtime.DataTarget.DataReader;
        ulong first = count <= 0 ? 0 : ObjectReader.FirstElement(array, type, count);
        if (first == 0)
        {
            yield break;
        }

        int perRead = Math.Max(1, BufferBytes / size);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(perRead * size);
        try
        {
            for (int start = 0; start < count; start += perRead)
            {
                int elements = Math.Min(perRead, count - start);
                if (memory.Read(first + ((ulong)start * (ulong)size), buffer.AsSpan(0, elements * size)) != elements * size)
                {
                    yield break;
                }

                for (int i = 0; i < elements; i++)
                {
                    yield return buffer.AsMemory(i * size, size);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
