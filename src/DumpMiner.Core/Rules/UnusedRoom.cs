// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>What the arrays of a collection, a stream or a text have room for, against what they hold.</summary>
/// <param name="Capacity">The items that the arrays have room for: bytes for a stream, characters for a text.</param>
/// <param name="Items">The items held.</param>
/// <param name="Bytes">The size of the arrays.</param>
internal readonly record struct UnusedRoom(long Capacity, long Items, long Bytes)
{
    // The type without its arguments, the arrays it owns with the one that has a place per item first, the field that
    // counts the places used, and the field that counts those of them that are free again.
    private static readonly Dictionary<string, (string[] Arrays, string Used, string? Free)> Known = new(StringComparer.Ordinal)
    {
        ["System.Collections.Generic.List"] = (["_items"], "_size", null),
        ["System.Collections.Generic.Queue"] = (["_array"], "_size", null),
        ["System.Collections.Generic.Stack"] = (["_array"], "_size", null),
        ["System.Collections.Generic.PriorityQueue"] = (["_nodes"], "_size", null),
        ["System.Collections.Generic.Dictionary"] = (["_entries", "_buckets"], "_count", "_freeCount"),
        ["System.Collections.Generic.HashSet"] = (["_entries", "_buckets"], "_count", "_freeCount"),
        ["System.Collections.Generic.SortedList"] = (["keys", "values"], "_size", null),
        ["System.Collections.ArrayList"] = (["_items"], "_size", null),
        ["System.Collections.Hashtable"] = (["_buckets"], "_count", null),
        ["System.Buffers.ArrayBufferWriter"] = (["_buffer"], "_index", null),
        ["System.IO.MemoryStream"] = (["_buffer"], "_length", null),
        ["System.Text.StringBuilder"] = (["m_ChunkChars"], "m_ChunkLength", null),
    };

    /// <summary>Whether <see cref="Of"/> knows how objects of a type keep their items.</summary>
    public static bool IsKnown(string typeName) => Known.ContainsKey(WithoutArguments(typeName));

    /// <summary>The room of an object; null for a type that is not known, or when the dump lacks its memory.</summary>
    public static UnusedRoom? Of(ClrObject collection)
    {
        if (collection.Type?.DisplayName is not { } name || !Known.TryGetValue(WithoutArguments(name), out (string[] Arrays, string Used, string? Free) known) ||
            !collection.TryReadField(known.Used, out int used))
        {
            return null;
        }

        long capacity = 0;
        long bytes = 0;
        foreach (string field in known.Arrays)
        {
            if (!collection.TryReadObjectField(field, out ClrObject array) || !array.IsValid || !array.IsArray)
            {
                return null;
            }

            capacity = capacity == 0 ? array.AsArray().Length : capacity;
            bytes += (long)array.Size;
        }

        return new UnusedRoom(capacity, known.Free is null || !collection.TryReadField(known.Free, out int free) ? used : used - free, bytes);
    }

    private static string WithoutArguments(string typeName) => typeName.IndexOf('<', StringComparison.Ordinal) is > 0 and var arguments ? typeName[..arguments] : typeName;
}
