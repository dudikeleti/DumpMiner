// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Tests.Graphs;

namespace DumpMiner.Tests.Analysis;

public sealed class JointRetentionTests
{
    private const int Items = 4;
    private const int IndexRoot = 1;
    private const int ListRoot = 2;
    private const int Dictionary = 3;
    private const int Entries = 4;
    private const int List = 5;
    private const int FirstNode = 6;
    private const int FirstItem = FirstNode + Items;
    private const int FirstKey = FirstItem + Items;
    private const int FirstDetails = FirstKey + Items;
    private const int Other = FirstDetails + Items;
    private const int StackRoot = Other + 1;

    // Bytes of a list node, an item, its key and its details.
    private const long ItemBytes = 48 + 40 + 40 + 56;

    [Fact]
    public void An_index_and_a_list_over_the_same_items_keep_them_alive_together()
    {
        (CompressedGraph graph, RetainedIndex index) = Cache(otherReferrer: false);

        var joint = JointRetention.Compute(graph, index, Size, [Dictionary, List], [], TestContext.Current.CancellationToken);

        // The list keeps nothing alive alone: its nodes reference it, and the index references them.
        Assert.Equal(40, index.Retained(List));
        JointHolding list = joint.Measure(List, 0, TestContext.Current.CancellationToken)!;
        Assert.Equal(40 + (Items * ItemBytes), list.Bytes);
        Assert.Equal([Dictionary], list.CoHolders);
        JointHolding dictionary = joint.Measure(Dictionary, 0, TestContext.Current.CancellationToken)!;
        Assert.Equal(80 + 100 + (Items * ItemBytes), dictionary.Bytes);
        Assert.Equal([List], dictionary.CoHolders);
        Assert.Equal(ListRoot, joint.Referrer(List));
        Assert.Equal(IndexRoot, joint.Referrer(Dictionary));
        Assert.Null(joint.Measure(List, 40 + (Items * ItemBytes) + 1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void An_object_that_is_no_holder_keeps_what_it_references_out_of_the_joint_size()
    {
        (CompressedGraph graph, RetainedIndex index) = Cache(otherReferrer: true);

        var joint = JointRetention.Compute(graph, index, Size, [Dictionary, List], [], TestContext.Current.CancellationToken);

        // The first item, its key and its details stay alive through the other object.
        JointHolding list = joint.Measure(List, 0, TestContext.Current.CancellationToken)!;
        Assert.Equal(40 + (Items * ItemBytes) - (40 + 40 + 56), list.Bytes);
        Assert.Equal([Dictionary], list.CoHolders);
    }

    [Fact]
    public void A_stack_that_holds_one_node_of_the_list_hides_nothing_when_left_out()
    {
        (CompressedGraph graph, RetainedIndex index) = Cache(otherReferrer: false, stackHoldsNode: true);

        // Entered, the stack reaches every node through the ring, and every item through the nodes: neither collection
        // seems to keep anything alive but its own objects.
        var entered = JointRetention.Compute(graph, index, Size, [Dictionary, List], [], TestContext.Current.CancellationToken);
        JointHolding enteredList = entered.Measure(List, 0, TestContext.Current.CancellationToken)!;
        Assert.Equal(40, enteredList.Bytes);
        Assert.Empty(enteredList.CoHolders);

        var joint = JointRetention.Compute(graph, index, Size, [Dictionary, List], [StackRoot], TestContext.Current.CancellationToken);

        JointHolding list = joint.Measure(List, 0, TestContext.Current.CancellationToken)!;
        Assert.Equal(40 + (Items * ItemBytes), list.Bytes);
        Assert.Equal([Dictionary], list.CoHolders);
        JointHolding dictionary = joint.Measure(Dictionary, 0, TestContext.Current.CancellationToken)!;
        Assert.Equal(80 + 100 + (Items * ItemBytes), dictionary.Bytes);
        Assert.Equal([List], dictionary.CoHolders);
        Assert.Equal(ListRoot, joint.Referrer(List));
    }

    [Fact]
    public void A_holder_reached_only_through_another_holder_is_measured_with_it()
    {
        // 0 -> 1 -> outer (2) -> inner (3) -> 4 -> 3: the inner holder is reached only through the outer one.
        var graph = CompressedGraph.FromEdges(5, [(0, 1), (1, 2), (2, 3), (3, 4), (4, 3)]);
        long[] sizes = [0, 0, 10, 20, 30];
        var index = RetainedIndex.Compute(graph, node => sizes[node], TestContext.Current.CancellationToken);

        var joint = JointRetention.Compute(graph, index, node => sizes[node], [2, 3], [], TestContext.Current.CancellationToken);

        Assert.Null(joint.Measure(3, 0, TestContext.Current.CancellationToken));
        Assert.Equal(-1, joint.Referrer(3));
        JointHolding outer = joint.Measure(2, 0, TestContext.Current.CancellationToken)!;
        Assert.Equal(60, outer.Bytes);
        Assert.Empty(outer.CoHolders);
    }

    /// <summary>
    /// What a holder is measured to keep alive with its co-holders is freed when they are all removed, and each
    /// co-holder is needed for it: with any one of them left, an object of it stays reachable.
    /// </summary>
    [Fact]
    public void Two_thousand_random_heaps_free_what_is_measured_and_need_every_co_holder()
    {
        var random = new Random(20261215);
        int mismatches = 0;
        int shared = 0;
        for (int round = 0; round < 2_000; round++)
        {
            int nodeCount = random.Next(2, 200);
            using CompressedGraph graph = HeapLikeGraph.Create(random, nodeCount);
            long[] sizes = [0, .. Enumerable.Range(1, nodeCount - 1).Select(_ => (long)random.Next(1, 1000))];
            var index = RetainedIndex.Compute(graph, node => sizes[node], TestContext.Current.CancellationToken);
            HashSet<int> holders = [.. Enumerable.Range(1, nodeCount - 1).Where(_ => random.NextDouble() < 0.15)];

            // In every other heap, node 0 also references transient roots, which the marking does not enter from node 0;
            // other objects can still reference them.
            HashSet<int> transient = round % 2 == 0 ? [] : [.. graph.Successors(0).ToArray().Where(node => !holders.Contains(node) && random.NextDouble() < 0.5)];
            bool[] FromNodeZero(Func<int, bool> enters)
            {
                bool[] reached = Reach(graph, [.. graph.Successors(0).ToArray().Where(node => !transient.Contains(node) && enters(node))], enters);
                reached[0] = true;
                return reached;
            }

            var joint = JointRetention.Compute(graph, index, node => sizes[node], holders, transient, TestContext.Current.CancellationToken);

            bool[] marked = FromNodeZero(node => !holders.Contains(node));
            bool[] entries = new bool[nodeCount];
            for (int node = 0; node < nodeCount; node++)
            {
                foreach (int target in graph.Successors(node))
                {
                    entries[target] |= marked[node] && holders.Contains(target);
                }
            }

            foreach (int holder in holders)
            {
                JointHolding? measured = joint.Measure(holder, 0, TestContext.Current.CancellationToken);
                if (index.IsDeadEnd(holder))
                {
                    // Everything below a dead end has a single referrer.
                    mismatches += measured is { CoHolders.Count: 0 } && measured.Bytes == index.Retained(holder) ? 0 : 1;
                    continue;
                }

                if (!entries[holder] || measured is null)
                {
                    mismatches += entries[holder] == (measured is not null) ? 0 : 1;
                    continue;
                }

                // What the holder reaches through objects that only holders lead to, without entering another entry, and
                // the other entries that reach it, or the holder itself, the same way.
                bool[] reached = Reach(graph, [holder], node => !marked[node] && !entries[node]);
                HashSet<int> expectedCoHolders = [.. holders.Where(other => other != holder && entries[other]
                    && Reach(graph, [other], node => !marked[node] && !entries[node]).Index().Any(r => r.Item && graph.Successors(r.Index).ToArray().Any(target => reached[target])))];
                long expectedBytes = Enumerable.Range(0, nodeCount).Where(node => reached[node]).Sum(node => sizes[node]);

                // Without the holder and its co-holders, none of it is reachable. With one co-holder left, an object of it
                // is, or something only holders lead to references the holder, which would keep it alive if only the
                // references from outside the holders to it were gone.
                bool[] kept = FromNodeZero(node => node != holder && !measured.CoHolders.Contains(node));
                bool frees = Enumerable.Range(0, nodeCount).All(node => !reached[node] || !kept[node]);
                bool needsEach = measured.CoHolders.All(coHolder =>
                {
                    bool[] withIt = FromNodeZero(node => node != holder && (node == coHolder || !measured.CoHolders.Contains(node)));
                    return Enumerable.Range(0, nodeCount).Any(node => withIt[node] && (reached[node] || (!marked[node] && graph.Successors(node).Contains(holder))));
                });

                if (measured.Bytes != expectedBytes || !expectedCoHolders.SetEquals(measured.CoHolders) || !frees || !needsEach
                    || (measured.CoHolders.Count == 0 && transient.Count == 0 && measured.Bytes != index.Retained(holder)))
                {
                    mismatches++;
                }

                shared += measured.CoHolders.Count > 0 ? 1 : 0;
            }
        }

        Assert.Equal(0, mismatches);
        Assert.True(shared > 100, $"Only {shared} holders shared their objects.");
    }

    private static long Size(int node) => node switch
    {
        Dictionary => 80,
        Entries => 100,
        List => 40,
        >= FirstNode and < FirstItem => 48,
        >= FirstItem and < FirstKey => 40,
        >= FirstKey and < FirstDetails => 40,
        >= FirstDetails and < Other => 56,
        Other => 24,
        _ => 0,
    };

    // A least-recently-used cache: 0 -> index root -> dictionary -> entries -> each node and each key; 0 -> list root
    // -> list -> its head; the nodes form a ring both ways, and each references the list and its item, which references
    // its key and its details. Another object, reached from the index root, can also reference the first item, and a
    // thread's stack the second node.
    private static (CompressedGraph Graph, RetainedIndex Index) Cache(bool otherReferrer, bool stackHoldsNode = false)
    {
        List<(int, int)> edges = [(0, IndexRoot), (0, ListRoot), (IndexRoot, Dictionary), (Dictionary, Entries), (ListRoot, List), (List, FirstNode)];
        for (int i = 0; i < Items; i++)
        {
            int node = FirstNode + i;
            edges.AddRange([(node, FirstNode + ((i + 1) % Items)), (node, FirstNode + ((i + Items - 1) % Items)), (node, List), (node, FirstItem + i)]);
            edges.AddRange([(FirstItem + i, FirstKey + i), (FirstItem + i, FirstDetails + i), (Entries, node), (Entries, FirstKey + i)]);
        }

        if (otherReferrer)
        {
            edges.AddRange([(IndexRoot, Other), (Other, FirstItem)]);
        }

        if (stackHoldsNode)
        {
            edges.AddRange([(0, StackRoot), (StackRoot, FirstNode + 1)]);
        }

        var graph = CompressedGraph.FromEdges(StackRoot + 1, edges);
        return (graph, RetainedIndex.Compute(graph, Size, TestContext.Current.CancellationToken));
    }

    private static bool[] Reach(CompressedGraph graph, IEnumerable<int> from, Func<int, bool> enters)
    {
        bool[] reached = new bool[graph.NodeCount];
        Stack<int> pending = [];
        foreach (int node in from)
        {
            reached[node] = true;
            pending.Push(node);
        }

        while (pending.TryPop(out int node))
        {
            foreach (int target in graph.Successors(node))
            {
                if (!reached[target] && enters(target))
                {
                    reached[target] = true;
                    pending.Push(target);
                }
            }
        }

        return reached;
    }
}
