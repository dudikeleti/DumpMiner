// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// An unbounded least-recently-used cache in a heap of several GB: every item has several referrers, so the heap is a
/// graph, not the tree of <see cref="LargeHeapScenario"/>, and measures what retained sizes cost on a realistic shape.
/// </summary>
internal sealed class LargeCacheScenario : Scenario
{
    // On x64 an item takes 28 bytes of the index's arrays, a 48-byte list node, a 40-byte item, a 40-byte key and a
    // 56-byte array of details.
    private const int BytesPerItem = 212;

    public override string Name => "large-cache";

    public override string Title => "Least-recently-used cache that never evicts, in a heap of several GB (on demand)";

    public override string Description =>
        "ProductLookup indexes every product it has seen by SKU in a dictionary and keeps it in a linked list from the " +
        "most to the least recently used, the usual shape of an LRU cache, until the heap reaches the requested size " +
        "(10 GB unless generate --heap-gb says otherwise). Its eviction compares the limit with the number of evictions " +
        "instead of the number of items, so it never evicts. Every list node is referenced by the dictionary and by its " +
        "neighbours, and every key by the dictionary and by its item, so most objects have several referrers: the case " +
        "measures the cost of retained sizes on a heap shaped like a production cache. A request thread holds the node " +
        "of one item in a local variable while it waits, which reaches every other node through its neighbours. " +
        "Generated only on request: the dump is as large as the heap.";

    public override string Problem => "memory-growth";

    public override bool OnDemand => true;

    // The index and the list keep the items alive together, so neither retains them alone: a finding names the index
    // the items are found by, and may name the list too. The index's own arrays are large enough to retain on their own.
    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Field(facts["index"]!.GetValue<string>()), Subject.Type(facts["itemType"]!.GetValue<string>())])];

    public override IReadOnlyList<ExpectedFinding> Tolerated(JsonObject facts) =>
        [new("large-retention", [Subject.Field(facts["index"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        long heapBytes = (long)(double.Parse(Environment.GetEnvironmentVariable(LargeHeapScenario.HeapSizeVariable) ?? "10", CultureInfo.InvariantCulture) * (1L << 30));
        int items = checked((int)(heapBytes / BytesPerItem));
        Lookups.ProductLookup.Reserve(items);
        for (int i = 0; i < items; i++)
        {
            Lookups.ProductLookup.Add(i.ToString("x8", CultureInfo.InvariantCulture), new byte[Lookups.CachedProduct.DetailsSize]);
        }

        using var holding = new ManualResetEventSlim();
        var request = new Thread(HoldNode) { IsBackground = true, Name = "request" };
        request.Start((Sku: (items / 2).ToString("x8", CultureInfo.InvariantCulture), Holding: holding));
        holding.Wait();

        return new JsonObject
        {
            ["heapBytesRequested"] = heapBytes,
            ["itemType"] = typeof(Lookups.CachedProduct).FullName,
            ["itemCount"] = items,
            ["capacity"] = Lookups.ProductLookup.Capacity,
            ["index"] = "DumpMiner.Corpus.Scenarios.Lookups.ProductLookup.Index",
            ["recency"] = "DumpMiner.Corpus.Scenarios.Lookups.ProductLookup.Recency",
            ["requestThread"] = request.ManagedThreadId,
        };
    }

    // A request that read an item keeps its node in a live local variable while it waits: a thread's stack then reaches
    // the whole list, which must not hide what the index and the list keep alive.
    private static void HoldNode(object? state)
    {
        var (sku, holding) = ((string Sku, ManualResetEventSlim Holding))state!;
        LinkedListNode<Lookups.CachedProduct>? node = Lookups.ProductLookup.Peek(sku);
        holding.Set();
        Thread.Sleep(Timeout.Infinite);
        GC.KeepAlive(node);
    }
}
