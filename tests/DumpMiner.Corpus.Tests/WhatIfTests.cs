// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Evaluation;

namespace DumpMiner.Tests.Corpus;

/// <summary>Checks what-if reports against the dominators of every corpus dump's live heap.</summary>
public sealed class WhatIfTests
{
    private static readonly RetainedOptions All = new() { Top = 0, MinBytes = 0 };

    public static TheoryData<string> Cases => CorpusCase.Ids();

    /// <summary>Cases with a retention label whose holder is a field.</summary>
    public static TheoryData<string> HeldCases => [.. CorpusCase.Ids().Select(row => row.Data)
        .Where(id => id == CorpusCase.NoCorpus || Held(CorpusCase.Load(id)).Any())];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Cutting_a_root_frees_exactly_what_it_retains(string id)
    {
        using DumpSession session = Open(id);
        RetainedReport retained = RetainedAnalysis.Measure(session, All, TestContext.Current.CancellationToken);
        HashSet<string> repeated = [.. retained.Roots!.Items.GroupBy(r => r.Name).Where(g => g.Count() > 1).Select(g => g.Key)];
        Assert.SkipWhen(retained.Roots.Items.FirstOrDefault(r => r.RetainedBytes > 0 && !repeated.Contains(r.Name)) is null, "No root retains anything by itself.");
        RetainedRoot root = retained.Roots.Items.First(r => r.RetainedBytes > 0 && !repeated.Contains(r.Name));

        WhatIfReport report = WhatIfAnalysis.Measure(session, [new HeapCut(HeapCutKind.Root, root.Name)], All, TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        Assert.Equal(new HeapTotals(retained.Heap!.LiveObjects, retained.Heap.LiveBytes), report.Before);
        Assert.Equal(root.RetainedBytes, report.Freed!.Bytes);
        Assert.Equal(report.Before!.LiveBytes - report.Freed.Bytes, report.After!.LiveBytes);
        Assert.Equal(report.Before.LiveObjects - report.Freed.Objects, report.After.LiveObjects);
        Assert.Equal(report.Freed.Bytes, report.Freed.Types.Items.Sum(t => t.Bytes));
    }

    /// <summary>
    /// Detaching an owner frees exactly the objects that the roots reach only through it or an owner below it: at least
    /// what it retains, more when objects outside it were kept alive only by several of its objects together. Another
    /// owner can still have its signature afterwards: objects it shared, which now only its parent holds.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void Detaching_an_owner_frees_what_the_roots_reach_only_through_it(string id)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using DumpSession session = Open(id);
        var heap = new HeapGraph(session.Runtime!, cancellationToken);
        RetainedReport retained = RetainedAnalysis.Measure(session.Summary, heap, All, Stopwatch.GetTimestamp(), cancellationToken);
        RetainedOwner owner = retained.Owners!.Items.First(o => o.Parent is not null);
        long objects = Subtree(retained.Owners.Items, owner).Sum(o => o.ObjectCount);

        WhatIfReport report = WhatIfAnalysis.Measure(session.Summary, heap, [new HeapCut(HeapCutKind.Owner, owner.Signature)], All, Stopwatch.GetTimestamp(), cancellationToken);

        Assert.True(report.Freed!.Bytes >= owner.RetainedBytes, $"{report.Freed.Bytes} freed, {owner.RetainedBytes} retained");
        Assert.True(report.Freed.Objects >= objects, $"{report.Freed.Objects} freed, {objects} in the owner");
        Assert.Equal(ReachedOnlyThrough(heap, owner.Signature, cancellationToken), [.. report.Freed.Types.Items.OrderBy(t => t.Type, StringComparer.Ordinal)]);
    }

    /// <summary>Removing the holder a retention label names frees the objects of the type it names, unless another holder keeps them.</summary>
    [Theory]
    [MemberData(nameof(HeldCases))]
    public void Cutting_the_labelled_holder_frees_the_labelled_type(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = Open(id);
        RetainedReport retained = RetainedAnalysis.Measure(session, All, TestContext.Current.CancellationToken);
        HashSet<string> roots = [.. retained.Roots!.Items.Select(r => r.Name)];

        foreach ((string holder, string type) in Held(corpusCase))
        {
            HeapCut cut = roots.Contains(holder) ? new HeapCut(HeapCutKind.Root, holder) : new HeapCut(HeapCutKind.Field, holder);
            WhatIfReport report = WhatIfAnalysis.Measure(session, [cut], All, TestContext.Current.CancellationToken);

            // When the case names another holder of what the field holds, cutting the field alone frees none of it.
            bool alone = !corpusCase.Facts.ContainsKey("alsoHeldBy");
            Assert.True(report.Freed!.Types.Items.Any(t => t.Type == type) == alone, $"{cut} frees {string.Join(", ", report.Freed.Types.Items.Take(5).Select(t => t.Type))}: {type} {(alone ? "missing" : "freed")}");
        }
    }

    private static DumpSession Open(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        return DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
    }

    // The live objects, by type, that a walk from the roots reaches only through the owner with the signature or an
    // owner below it.
    private static List<FreedType> ReachedOnlyThrough(HeapGraph heap, string signature, CancellationToken cancellationToken)
    {
        using HeapDominators dominators = HeapDominators.Compute(heap, cancellationToken);
        ReferenceGraph graph = dominators.Graph;
        int[] ownerOf = new int[graph.NodeCount];
        HeapOwners owners = HeapOwners.Compute(dominators, cancellationToken, (node, owner) => ownerOf[node] = owner + 1);
        string[] signatures = [.. owners.Owners.Select(owners.Signature)];
        bool[] detached = [false, .. owners.Owners.Select(o => owners.Chain(o).Any(c => signatures[c.Number] == signature))];
        bool[] live = Reach(graph, static _ => true);
        bool[] kept = Reach(graph, node => !detached[ownerOf[node]]);
        return [.. Enumerable.Range(graph.FirstObject, graph.ObjectCount)
            .Where(node => live[node] && !kept[node])
            .GroupBy(node => graph.Type(node)?.Name ?? HeapGraph.UnknownType, StringComparer.Ordinal)
            .Select(type => new FreedType(type.Key, type.Count(), type.Sum(graph.Size)))
            .OrderBy(type => type.Type, StringComparer.Ordinal)];
    }

    private static bool[] Reach(ReferenceGraph graph, Func<int, bool> enters)
    {
        bool[] reached = new bool[graph.NodeCount];
        reached[ReferenceGraph.VirtualRoot] = true;
        Stack<int> pending = new([ReferenceGraph.VirtualRoot]);
        while (pending.TryPop(out int node))
        {
            for (int edge = graph.Graph.Offsets[node]; edge < graph.Graph.Offsets[node + 1]; edge++)
            {
                int target = graph.Graph.Targets[edge];
                if (!reached[target] && enters(target))
                {
                    reached[target] = true;
                    pending.Push(target);
                }
            }
        }

        return reached;
    }

    private static IEnumerable<RetainedOwner> Subtree(IReadOnlyList<RetainedOwner> owners, RetainedOwner top)
    {
        HashSet<string> inside = [top.Signature];
        foreach (RetainedOwner owner in owners)
        {
            if (owner == top || (owner.Parent is { } parent && inside.Contains(parent) && inside.Add(owner.Signature)))
            {
                yield return owner;
            }
        }
    }

    // The field and type subjects of each expected retention label that names both.
    private static IEnumerable<(string Holder, string Type)> Held(CorpusCase corpusCase) =>
        from label in corpusCase.Expected
        where label.Problem is "memory-leak" or "memory-growth" or "large-retention"
        from field in label.Subjects.Where(s => s.Kind == SubjectKind.Field)
        from type in label.Subjects.Where(s => s.Kind == SubjectKind.Type)
        select (field.Id, type.Id);
}
