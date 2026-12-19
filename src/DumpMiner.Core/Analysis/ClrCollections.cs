// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Collections of the base class library whose state shows how they were changed.</summary>
internal enum CollectionKind
{
    List,
    Dictionary,
    HashSet,
    Queue,
    Stack,
    LinkedList,
}

/// <summary>
/// How a collection was changed, read from its fields. Adding one item increments the version by one. Removing an
/// item, clearing, and replacing or sorting list items increment it too, except that a dictionary or set leaves a
/// free slot for a removed item instead, and replacing a dictionary value changes nothing. So a version equal to the
/// count, with no free slot, means every change added one item. The exception is <c>List&lt;T&gt;.AddRange</c>, which
/// increments the version once for all its items, so a list filled that way can reach the same numbers after
/// removals. A linked list has no such exception: each <c>Add*</c> increments both its count and its version, each
/// <c>Remove*</c> decrements the count and increments the version, and <c>Clear</c> zeroes the count and increments
/// the version, so its version equals its count only when nothing was removed. <c>FreeSlots</c> counts the slots of
/// removed items not reused yet, in dictionaries and sets.
/// </summary>
internal readonly record struct CollectionHistory(int Count, int Version, int FreeSlots)
{
    public bool NothingRemoved => FreeSlots == 0 && Version == Count;
}

/// <summary>
/// The fields of a recognized collection type that hold its items and its history: <c>Storage</c> is the array of
/// items, or the first node of a linked list; <c>Free</c> is null for a list, queue, stack or linked list.
/// </summary>
internal sealed record CollectionLayout(
    CollectionKind Kind,
    ClrInstanceField Storage,
    ClrInstanceField Count,
    ClrInstanceField Version,
    ClrInstanceField? Free);

internal static class ClrCollections
{
    private const string Generic = "System.Collections.Generic.";

    /// <summary>The objects in a one-dimensional array of references, up to <paramref name="max"/>; null for any other object.</summary>
    public static IEnumerable<ClrObject>? Elements(ClrObject obj, int max)
    {
        if (!obj.IsArray || obj.AsArray() is not { Rank: 1 } array || array.Type.ComponentType?.IsObjectReference != true)
        {
            return null;
        }

        return Read(array, Math.Clamp(array.Length, 0, max));

        static IEnumerable<ClrObject> Read(ClrArray array, int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (array.GetObjectValue(i) is { IsValid: true } element)
                {
                    yield return element;
                }
            }
        }
    }

    /// <summary>
    /// The layout of a recognized collection type; null for other types and for field names this version does not
    /// know, such as those of .NET Framework's dictionary.
    /// </summary>
    public static CollectionLayout? Layout(ClrType type)
    {
        // A nested type (Dictionary<K, V>+KeyCollection) or an array of collections is not a collection itself.
        if (type.DisplayName is not { } name || !name.StartsWith(Generic, StringComparison.Ordinal) || !name.EndsWith('>'))
        {
            return null;
        }

        ReadOnlySpan<char> simple = name.AsSpan(Generic.Length, name.IndexOf('<', StringComparison.Ordinal) - Generic.Length);
        return simple switch
        {
            "List" => Create(CollectionKind.List, "_items", "_size", free: null),
            "Queue" => Create(CollectionKind.Queue, "_array", "_size", free: null),
            "Stack" => Create(CollectionKind.Stack, "_array", "_size", free: null),
            "Dictionary" => Create(CollectionKind.Dictionary, "_entries", "_count", "_freeCount"),
            "HashSet" => Create(CollectionKind.HashSet, "_entries", "_count", "_freeCount"),
            "LinkedList" => Create(CollectionKind.LinkedList, "head", "count", free: null, version: "version"),
            _ => null,
        };

        CollectionLayout? Create(CollectionKind kind, string storage, string count, string? free, string version = "_version") =>
            (type.GetFieldByName(storage), type.GetFieldByName(count), type.GetFieldByName(version), free is null ? null : type.GetFieldByName(free)) is ({ } s, { } c, { } v, var f)
            && (free is null || f is not null)
                ? new CollectionLayout(kind, s, c, v, f)
                : null;
    }

    public static CollectionHistory ReadHistory(ClrObject collection, CollectionLayout layout)
    {
        int count = layout.Count.Read<int>(collection.Address, interior: false);
        int free = layout.Free?.Read<int>(collection.Address, interior: false) ?? 0;
        return new CollectionHistory(count - free, layout.Version.Read<int>(collection.Address, interior: false), free);
    }

    /// <summary>
    /// The most common type among the first <paramref name="sample"/> items: values for a dictionary, the values of the
    /// nodes for a linked list, elements otherwise. When the items are values, not objects, their declared type; null
    /// when no item could be read.
    /// </summary>
    public static string? MostCommonItemType(ClrObject collection, CollectionLayout layout, int sample)
    {
        if (layout.Kind == CollectionKind.LinkedList)
        {
            return MostCommonNodeItemType(collection, layout, sample);
        }

        if (layout.Storage.ReadObject(collection.Address, interior: false) is not { IsValid: true, IsArray: true } storage
            || storage.Type?.ComponentType is not { } component)
        {
            return null;
        }

        ClrInstanceField? value = layout.Kind is CollectionKind.Dictionary ? component.GetFieldByName("value") : null;
        if (!(value?.IsObjectReference ?? component.IsObjectReference))
        {
            return (value?.Type ?? component).DisplayName;
        }

        return MostCommonType(value is null
            ? storage.EnumerateReferences(carefully: true, considerDependantHandles: false)
            : DictionaryValues(storage.AsArray()), sample);
    }

    private static string? MostCommonType(IEnumerable<ClrObject> items, int sample)
    {
        KeyValuePair<string, int>[] counts = [.. items.Take(sample).Select(static item => item.Type?.DisplayName).OfType<string>().CountBy(static type => type)];
        return counts.Length > 0 ? counts.MaxBy(static c => c.Value).Key : null;
    }

    // A linked list's nodes form a ring from its head, each with one item.
    private static string? MostCommonNodeItemType(ClrObject list, CollectionLayout layout, int sample)
    {
        if (layout.Storage.ReadObject(list.Address, interior: false) is not { IsValid: true, Type: { } nodeType } head
            || nodeType.GetFieldByName("item") is not { } item
            || nodeType.GetFieldByName("next") is not { } next)
        {
            return null;
        }

        return item.IsObjectReference ? MostCommonType(NodeItems(head, item, next), sample) : item.Type?.DisplayName;

        static IEnumerable<ClrObject> NodeItems(ClrObject head, ClrInstanceField item, ClrInstanceField next)
        {
            ClrObject node = head;
            do
            {
                if (item.ReadObject(node.Address, interior: false) is { IsValid: true } value)
                {
                    yield return value;
                }

                node = next.ReadObject(node.Address, interior: false);
            }
            while (node.IsValid && node.Address != head.Address);
        }
    }

    // ClrMD does not say which field of a struct array element a reference comes from, so values are read per entry.
    private static IEnumerable<ClrObject> DictionaryValues(ClrArray entries)
    {
        for (int i = 0; i < entries.Length; i++)
        {
            if (entries.GetStructValue(i).ReadObjectField("value") is { IsValid: true } item)
            {
                yield return item;
            }
        }
    }
}
