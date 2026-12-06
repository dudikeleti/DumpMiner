// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Tests.Graphs;

namespace DumpMiner.Tests.Corpus;

/// <summary>Checks the dominator tree and retained sizes of every corpus dump's live heap.</summary>
public sealed class HeapDominatorTests
{
    // The independent algorithm can be quadratic, so it checks dumps up to this many objects (all of the corpus but
    // the on-demand large heap).
    private const int MaxCheckedObjects = 1_000_000;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Dominators_match_an_independent_algorithm(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        var heap = new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken);

        var stopwatch = Stopwatch.StartNew();
        using var dominators = HeapDominators.Compute(heap, TestContext.Current.CancellationToken);
        TestContext.Current.SendDiagnosticMessage(string.Create(
            CultureInfo.InvariantCulture,
            $"{id}: {dominators.Graph.ObjectCount:N0} objects, {dominators.Graph.Roots.Count:N0} roots, {dominators.Graph.Graph.EdgeCount:N0} edges, {stopwatch.ElapsedMilliseconds} ms"));
        if (dominators.Graph.ObjectCount > MaxCheckedObjects)
        {
            return;
        }

        // The engine leaves dead ends out of the dominator computation; their dominator is their only referrer.
        CompressedGraph graph = dominators.Graph.Graph;
        int[] expected = IterativeDominators.Compute(graph);
        int[] referrer = new int[graph.NodeCount];
        for (int node = 0; node < graph.NodeCount; node++)
        {
            foreach (int target in graph.Successors(node))
            {
                referrer[target] = node;
            }
        }

        RetainedIndex index = dominators.Index;
        int[] mismatches = [.. Enumerable.Range(0, expected.Length).Where(node => (index.IsDeadEnd(node) ? referrer[node] : index.Dominator(node)) != expected[node])];
        Assert.True(mismatches.Length == 0, $"{mismatches.Length} of {expected.Length} nodes have another dominator, first {string.Join(", ", mismatches.Take(5))}");

        var whole = DominatorTree.Compute(graph, TestContext.Current.CancellationToken);
        long[] retained = whole.SumOverDominated(dominators.Graph.Size);
        Assert.All(Enumerable.Range(0, graph.NodeCount), node => Assert.Equal(retained[whole.Number(node)], index.Retained(node)));
        TestContext.Current.SendDiagnosticMessage(string.Create(CultureInfo.InvariantCulture, $"{id}: {index.KeptCount:N0} of {graph.NodeCount:N0} nodes kept"));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_virtual_root_retains_every_live_object(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        var heap = new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken);

        // Memory-mapped arrays here, in-memory ones in the test above, so both are checked on every OS.
        using IDisposable mapAll = LargeArrays.MapFrom(0);
        using var dominators = HeapDominators.Compute(heap, TestContext.Current.CancellationToken);

        Assert.Equal(dominators.Index.KeptCount, dominators.Index.Tree.ReachableCount);
        Assert.All(Enumerable.Range(0, dominators.Graph.NodeCount), node => Assert.True(dominators.Index.KeptNumber(node) >= 0 || dominators.Index.IsDeadEnd(node)));
        Assert.Equal(heap.LiveBytes, dominators.LiveBytes);
        Assert.Equal(heap.LiveBytes, dominators.Retained(ReferenceGraph.VirtualRoot));
    }
}
