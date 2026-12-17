// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Lookups;

internal sealed class CachedProduct(string sku, byte[] details)
{
    public const int DetailsSize = 32;

    public string Sku { get; } = sku;

    public byte[] Details { get; } = details;

    public long LastUsed { get; set; }
}

/// <summary>A least-recently-used cache: an index by key and a list from the most to the least recently used item.</summary>
internal static class ProductLookup
{
    private static readonly Dictionary<string, LinkedListNode<CachedProduct>> Index = new(StringComparer.Ordinal);
    private static readonly LinkedList<CachedProduct> Recency = new();

    // The defect: the limit is compared with the number of evictions, not of items, so nothing is ever evicted.
    private static int s_evicted;

    public static int Capacity { get; } = 100_000;

    public static void Reserve(int capacity) => Index.EnsureCapacity(capacity);

    /// <summary>The node of an item, without marking it used.</summary>
    public static LinkedListNode<CachedProduct>? Peek(string sku) => Index.GetValueOrDefault(sku);

    public static void Add(string sku, byte[] details)
    {
        LinkedListNode<CachedProduct> node = Recency.AddFirst(new CachedProduct(sku, details) { LastUsed = Index.Count });
        Index.Add(sku, node);
        if (s_evicted > Capacity && Recency.Last is { } oldest)
        {
            Recency.RemoveLast();
            Index.Remove(oldest.Value.Sku);
            s_evicted++;
        }
    }
}
