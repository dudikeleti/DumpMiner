// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Whether a hash table can find the entries again whose keys nothing else references. It holds two keys with the same
/// content only when it compares them by reference, or by a part that does: a new key with that content then never finds
/// the entry of an earlier one.
/// </summary>
/// <param name="Keys">How many keys were read, nearly all of which only the table references.</param>
/// <param name="Contents">How many different contents they have; null when those cannot be read to the end.</param>
/// <param name="ByReference">Whether a key equals only itself, so that code without a reference to it finds no entry.</param>
/// <param name="Type">The type of the keys.</param>
internal readonly record struct KeyContents(int Keys, int? Contents, bool ByReference, string Type)
{
    /// <summary>The keys that are read of one table.</summary>
    internal const int MaxKeys = 2_000;

    // What one key may consist of; a larger one, such as one that leads to the program's services, is not compared.
    private const int MaxObjects = 64;
    private const int MaxBytes = 1 << 14;

    /// <summary>
    /// Reads the keys of a <c>Dictionary</c>, a <c>HashSet</c> or a <c>ConcurrentDictionary</c>; null when they are no
    /// objects, and when something outside the table references more than a few of them.
    /// </summary>
    public static KeyContents? Read(HeapGraph heap, HeapDominators dominators, ClrObject table)
    {
        int tableNode = dominators.Graph.NodeOf(table.Address);
        HashSet<ulong> keys = [];
        HashSet<string> contents = new(StringComparer.Ordinal);
        Dictionary<ClrType, int> types = [];
        int read = 0;
        int compared = 0;
        foreach (ClrObject key in KeysOf(table).Take(MaxKeys))
        {
            read++;
            if (key.Type?.DisplayName is null || !IsOnlyIn(dominators, tableNode, key.Address) || !keys.Add(key.Address))
            {
                continue;
            }

            types[key.Type] = types.GetValueOrDefault(key.Type) + 1;
            if (ContentOf(heap, key) is { } content)
            {
                contents.Add(content);
                compared++;
            }
        }

        return keys.Count > 0 && IsNearlyAll(keys.Count)
            ? new KeyContents(read, IsNearlyAll(compared) ? contents.Count : null, HasDefaultComparer(table) && types.Keys.All(static t => !HasEquality(t)), types.MaxBy(static t => t.Value).Key.DisplayName!)
            : null;

        bool IsNearlyAll(int some) => some * 10L >= read * 9L;
    }

    // A table asks its comparer, and the default one asks the key. ConcurrentDictionary keeps its comparer in its tables.
    private static bool HasDefaultComparer(ClrObject table)
    {
        ClrObject owner = table.TryReadObjectField("_tables", out ClrObject tables) && tables.IsValid ? tables : table;
        return owner.TryReadObjectField("_comparer", out ClrObject comparer) &&
            (!comparer.IsValid || (comparer.Type?.DisplayName is { } name &&
                (name.StartsWith("System.Collections.Generic.ObjectEqualityComparer<", StringComparison.Ordinal) || name == "System.Collections.Generic.ReferenceEqualityComparer")));
    }

    private static bool HasEquality(ClrType type)
    {
        for (ClrType? declaring = type; declaring is { DisplayName: not ("System.Object" or null) }; declaring = declaring.BaseType)
        {
            // A type also lists the methods that it inherits and could override.
            if (declaring.Methods.Any(static m => m.Name == "Equals" && m.Signature?.StartsWith("System.Object.", StringComparison.Ordinal) != true))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsOnlyIn(HeapDominators dominators, int table, ulong key)
    {
        int node = dominators.Graph.NodeOf(key);
        for (int i = 0; i < MaxObjects && node >= 0; i++)
        {
            node = dominators.Index.Dominator(node);
            if (node == table)
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<ClrObject> KeysOf(ClrObject table)
    {
        if (table.Type?.DisplayName is not { } name)
        {
            return [];
        }

        if (name.StartsWith($"{HashSpread.ConcurrentDictionary}<", StringComparison.Ordinal))
        {
            return KeysOfNodes(table);
        }

        return ClrCollections.Layout(table.Type) is { Kind: CollectionKind.Dictionary or CollectionKind.HashSet } layout &&
            layout.Storage.ReadObject(table.Address, interior: false) is { IsValid: true, IsArray: true } entries &&
            entries.Type!.ComponentType?.GetFieldByName(layout.Kind == CollectionKind.HashSet ? "Value" : "key") is { IsObjectReference: true, Name: { } field }
                ? ClrCollections.Values(entries.AsArray(), field)
                : [];
    }

    private static IEnumerable<ClrObject> KeysOfNodes(ClrObject table)
    {
        if (!table.TryReadObjectField("_tables", out ClrObject tables) || !tables.IsValid || !tables.TryReadObjectField("_buckets", out ClrObject buckets) || !buckets.IsValid)
        {
            yield break;
        }

        foreach (ClrObject first in buckets.EnumerateReferences(carefully: true, considerDependantHandles: false))
        {
            ClrObject node = first;
            for (int links = 0; links <= MaxKeys && node.IsValid && node.TryReadObjectField("_key", out ClrObject key); links++)
            {
                if (key.IsValid)
                {
                    yield return key;
                }

                if (!node.TryReadObjectField("_next", out ClrObject next))
                {
                    break;
                }

                node = next;
            }
        }
    }

    // The bytes of a key and of all it consists of, with each reference as the number of the object that it leads to. What
    // describes a type or a member exists once, so its address stands for it.
    private static string? ContentOf(HeapGraph heap, ClrObject key)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        List<ClrObject> objects = [key];
        Dictionary<ulong, int> numbers = new() { [key.Address] = 0 };
        IDataReader memory = key.Type!.Heap.Runtime.DataTarget.DataReader;
        long total = 0;
        for (int next = 0; next < objects.Count; next++)
        {
            ClrObject obj = objects[next];
            total += (long)obj.Size;
            if (total > MaxBytes)
            {
                return null;
            }

            // An object's address is behind its header, so the last word of its size is the header of the next object.
            byte[] bytes = new byte[(int)obj.Size - memory.PointerSize];
            if (memory.Read(obj.Address, bytes) != bytes.Length)
            {
                return null;
            }

            foreach (ClrReference reference in obj.EnumerateReferencesWithFields(carefully: true, considerDependantHandles: false))
            {
                ClrObject target = reference.Object;
                int at = OffsetOf(bytes, target.Address, memory.PointerSize, reference.Offset);
                if (at < 0 || target.Type?.DisplayName is not { } type)
                {
                    return null;
                }

                if (type.StartsWith("System.RuntimeType", StringComparison.Ordinal) || type.StartsWith("System.Reflection.", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!numbers.TryGetValue(target.Address, out int number))
                {
                    if (objects.Count == MaxObjects)
                    {
                        return null;
                    }

                    numbers.Add(target.Address, number = objects.Count);
                    objects.Add(heap.GetObject(target.Address));
                }

                bytes.AsSpan(at, memory.PointerSize).Clear();
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), number + 1);
            }

            hash.AppendData(bytes);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // ClrMD counts the offset of a reference from the object or from its first field: the one where the reference is.
    private static int OffsetOf(byte[] bytes, ulong target, int pointerSize, int offset)
    {
        foreach (int at in (ReadOnlySpan<int>)[offset, offset + pointerSize])
        {
            if (at >= 0 && at + pointerSize <= bytes.Length && (pointerSize == sizeof(ulong) ? BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(at)) : BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at))) == target)
            {
                return at;
            }
        }

        return -1;
    }
}
