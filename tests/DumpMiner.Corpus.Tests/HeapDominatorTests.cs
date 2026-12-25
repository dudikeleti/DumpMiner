// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Evaluation;
using DumpMiner.Tests.Graphs;

namespace DumpMiner.Tests.Corpus;

/// <summary>Checks the dominator tree and retained sizes of every corpus dump's live heap.</summary>
public sealed class HeapDominatorTests
{
    // The independent algorithm can be quadratic, so it checks dumps up to this many objects (all of the corpus but
    // the on-demand large heap).
    private const int MaxCheckedObjects = 1_000_000;

    // How many objects the check of single objects may visit: a long chain of objects would take hours to check link by link.
    private const long MaxVisitedObjects = 100_000_000;

    private static readonly string[] RetentionProblems = ["memory-leak", "memory-growth", "large-retention"];

    // Facts of the scenarios that keep much memory in several places.
    private static readonly string[] SeveralHolders = ["leaks", "subscriptions", "jobContextIn", "tables", "queues", "offers", "outboxesIn"];

    public static TheoryData<string> Cases => CorpusCase.Ids();

    /// <summary>Cases with an expected or tolerated label of a problem that something retains memory.</summary>
    public static TheoryData<string> RetentionCases => [.. CorpusCase.Ids().Select(row => row.Data)
        .Where(id => id == CorpusCase.NoCorpus || Labels(CorpusCase.Load(id)).Any())];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Dominators_match_an_independent_algorithm(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        var heap = new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken, session: session);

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

        using var whole = DominatorTree.Compute(graph, TestContext.Current.CancellationToken);
        using LargeArray<long> sums = whole.SumOverDominated(dominators.Graph.Size);
        long[] retained = sums.Span.ToArray();
        Assert.All(Enumerable.Range(0, graph.NodeCount), node => Assert.Equal(retained[whole.Number(node)], index.Retained(node)));
        TestContext.Current.SendDiagnosticMessage(string.Create(CultureInfo.InvariantCulture, $"{id}: {index.KeptCount:N0} of {graph.NodeCount:N0} nodes kept"));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_object_reports_its_holder_and_what_it_retains_as_an_independent_algorithm_finds(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using var dominators = HeapDominators.Compute(new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken, session: session), TestContext.Current.CancellationToken);
        ReferenceGraph references = dominators.Graph;
        if (references.ObjectCount > MaxCheckedObjects)
        {
            return;
        }

        // The dominator tree from the independent algorithm, and the number of nodes in each node's subtree, summed
        // from the leaves up: children come after their parent in breadth-first order.
        CompressedGraph graph = references.Graph;
        int[] idom = IterativeDominators.Compute(graph);
        List<int>[] children = [.. Enumerable.Range(0, graph.NodeCount).Select(_ => new List<int>())];
        for (int node = 1; node < graph.NodeCount; node++)
        {
            if (idom[node] != DominatorTree.None)
            {
                children[idom[node]].Add(node);
            }
        }

        List<int> order = [0];
        for (int i = 0; i < order.Count; i++)
        {
            order.AddRange(children[order[i]]);
        }

        long[] subtree = new long[graph.NodeCount];
        for (int i = order.Count - 1; i >= 0; i--)
        {
            int node = order[i];
            subtree[node] += 1;
            if (node != 0)
            {
                subtree[idom[node]] += subtree[node];
            }
        }

        int step = 1 + (int)(subtree.Skip(references.FirstObject).Sum() / MaxVisitedObjects);
        for (int node = references.FirstObject; node < graph.NodeCount; node += step)
        {
            ObjectRetained retained = dominators.Object(references.Address(node));
            Assert.True(retained.Live);
            Assert.Equal((dominators.Retained(node), subtree[node]), (retained.Bytes, retained.Objects));
            int holder = idom[node];
            if (references.IsObject(holder))
            {
                Assert.Equal(Hex.Address(references.Address(holder)), retained.Dominator?.Address);
                Assert.Null(retained.Root);
            }
            else
            {
                Assert.Null(retained.Dominator);
                OwnerRoot expected = holder == ReferenceGraph.VirtualRoot ? new OwnerRoot(RootKind.Multiple, null)
                    : new OwnerRoot(references.Root(holder)!.Kind, references.Root(holder)!.Name);
                Assert.Equal(expected, retained.Root);
            }
        }

        // An object no root reaches retains nothing.
        ulong dead = session.Runtime!.Heap.EnumerateObjects(carefully: true).Where(o => o.IsValid && !o.IsFree).Select(o => o.Address).FirstOrDefault(a => references.NodeOf(a) < 0);
        if (dead != 0)
        {
            Assert.Equal(new ObjectRetained(Live: false, 0, 0, null, null), dominators.Object(dead));
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_virtual_root_retains_every_live_object(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        var heap = new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken, session: session);

        // Memory-mapped arrays here, in-memory ones in the test above, so both are checked on every OS.
        using IDisposable mapAll = LargeArrays.MapFrom(0);
        using var dominators = HeapDominators.Compute(heap, TestContext.Current.CancellationToken);

        Assert.Equal(dominators.Index.KeptCount, dominators.Index.Tree.ReachableCount);
        Assert.All(Enumerable.Range(0, dominators.Graph.NodeCount), node => Assert.True(dominators.Index.KeptNumber(node) >= 0 || dominators.Index.IsDeadEnd(node)));
        Assert.Equal(heap.LiveBytes, dominators.LiveBytes);
        Assert.Equal(heap.LiveBytes, dominators.Retained(ReferenceGraph.VirtualRoot));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Owners_and_dominated_sets_add_up_to_the_live_heap(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        var heap = new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken, session: session);
        using var dominators = HeapDominators.Compute(heap, TestContext.Current.CancellationToken);
        HeapOwners owners = HeapOwners.Compute(dominators, TestContext.Current.CancellationToken);
        ReferenceGraph graph = dominators.Graph;

        Assert.Equal(graph.ObjectCount, owners.Owners.Sum(o => o.ObjectCount));
        Assert.Equal(dominators.LiveBytes, owners.Owners.Where(o => o.Parent < 0).Sum(o => o.RetainedBytes));
        ILookup<int, HeapOwner> children = owners.Owners.ToLookup(o => o.Parent);
        Assert.All(owners.Owners, o => Assert.Equal(o.ShallowBytes + children[o.Number].Sum(c => c.RetainedBytes), o.RetainedBytes));
        Assert.All(owners.Owners, o => Assert.True(o.Depth <= HeapOwners.MaxDepth && (o.Parent < 0 || owners.Owners[o.Parent].Type != o.Type)));
        string[] signatures = [.. owners.Owners.Select(owners.Signature)];
        Assert.Equal(signatures.Length, signatures.Distinct(StringComparer.Ordinal).Count());

        int[] visits = new int[graph.NodeCount];
        dominators.Index.VisitDominated(ReferenceGraph.VirtualRoot, node => visits[node]++);
        Assert.All(visits, count => Assert.Equal(1, count));
        for (int root = ReferenceGraph.VirtualRoot + 1; root < graph.FirstObject; root++)
        {
            long bytes = 0;
            dominators.Index.VisitDominated(root, node => bytes += graph.Size(node));
            Assert.Equal(dominators.Retained(root), bytes);
        }
    }

    /// <summary>
    /// The gate of the retained report: following the owner that retains the most, and then its largest child while
    /// it holds most of that memory, passes every field and type of each retention label. Memory that several roots
    /// keep alive together, such as the items of a cache's index and list, has no root or field on its path, only types.
    /// </summary>
    [Theory]
    [MemberData(nameof(RetentionCases))]
    public void The_owner_that_retains_the_most_is_the_labelled_one(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(SeveralHolders.Any(corpusCase.Facts.ContainsKey), $"{id} has several holders of much memory, and the largest owner is on the path of one at most.");
        Assert.SkipWhen(corpusCase.Facts.ContainsKey("heldByHandles"), $"GC handles hold what the labelled fields of {id} lead to.");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        RetainedReport report = RetainedAnalysis.Measure(session, new RetainedOptions { Top = 0, MinBytes = 0 }, TestContext.Current.CancellationToken);

        RetainedOwner[] owners = [.. report.Owners!.Items];
        RetainedOwner top = owners.First(o => o.Parent is null);
        if (corpusCase.Facts.ContainsKey("alsoHeldBy"))
        {
            // The labelled field shares what it holds with another holder, so no single root owns it, and the largest
            // owner can only say that several roots hold it.
            Assert.Equal(RootKind.Multiple, top.Root.Kind);
            return;
        }

        List<RetainedOwner> chain = [top];
        while (owners.Where(o => o.Parent == chain[^1].Signature).MaxBy(o => o.RetainedBytes) is { } next && next.RetainedBytes * 2 > top.RetainedBytes)
        {
            chain.Add(next);
        }

        RetainedOwner last = chain[^1];
        HashSet<string> fields = [.. top.Root.Name is { } rootName ? [rootName] : Array.Empty<string>(),
            .. last.Steps.Skip(1).Zip(last.Steps).Where(p => p.First.Field is not null).Select(p => $"{p.Second.Type}.{p.First.Field}")];
        HashSet<string> types = [.. last.Steps.Select(s => s.Type)];
        string path = $"{top.Root.Kind} {top.Root.Name}: {string.Join(" > ", last.Steps.Select(s => $"{s.Field} {s.Type}"))}";
        Assert.All(Labels(corpusCase), label => Assert.All(label.Subjects, subject => Assert.True(
            subject.Kind switch
            {
                SubjectKind.Field => top.Root.Kind == RootKind.Multiple || fields.Contains(subject.Id),
                SubjectKind.Type => types.Contains(subject.Id),
                _ => true,
            },
            $"{label.Problem} subject {subject.Kind} {subject.Id} is not on the largest owner's path {path}")));
    }

    /// <summary>
    /// The engine measures a dump once and lists each page from that measurement: the listing must equal measuring
    /// again with the page's options.
    /// </summary>
    [Theory]
    [MemberData(nameof(RetentionCases))]
    public void Listing_a_measurement_with_other_options_equals_measuring_with_them(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        RetainedReport measured = RetainedAnalysis.Measure(session, new RetainedOptions { Top = 0, MinBytes = 1 << 10 }, TestContext.Current.CancellationToken);
        Assert.True(measured.Owners!.Total > 3, $"{id} has {measured.Owners.Total} owners of 1 KiB or more.");
        Assert.True(measured.Roots!.Total > 3, $"{id} has {measured.Roots.Total} roots of 1 KiB or more.");

        foreach (RetainedOptions options in (RetainedOptions[])[new() { Top = 0, MinBytes = 1 << 10 }, new() { Top = 3, MinBytes = 1 << 10 }, new() { Top = 2, MinBytes = 64 << 10 }, new() { Top = 0, MinBytes = 1 << 20 }, new() { Top = 0, MinBytes = 1L << 40 }])
        {
            RetainedReport expected = RetainedAnalysis.Measure(session, options, TestContext.Current.CancellationToken);
            Assert.Equal(WithoutTiming(expected), WithoutTiming(RetainedAnalysis.Narrow(measured, options)));
        }

        // A report that lists fewer items than the options ask for cannot be narrowed to them.
        Assert.Throws<ArgumentException>(() => RetainedAnalysis.Narrow(measured, new RetainedOptions { Top = 0, MinBytes = 1 }));
        Assert.Throws<ArgumentException>(() => RetainedAnalysis.Narrow(measured with { Thresholds = new RetainedThresholds(3, 1 << 10) }, new RetainedOptions { Top = 2, MinBytes = 1 << 10 }));

        static string WithoutTiming(RetainedReport report) =>
            JsonSerializer.Serialize(report with { Timing = new RetainedTiming(0, null, null) }, AnalysisJsonContext.Default.RetainedReport);
    }

    private static IEnumerable<LabelledFinding> Labels(CorpusCase corpusCase) =>
        corpusCase.Expected.Concat(corpusCase.Tolerated).Where(l => RetentionProblems.Contains(l.Problem));
}
