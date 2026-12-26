// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Evaluation;
using DumpMiner.Rules;

namespace DumpMiner.Tests.Corpus;

/// <summary>Checks what-if reports against the dominators of every corpus dump's live heap.</summary>
public sealed class WhatIfTests
{
    private static readonly RetainedOptions All = new() { Top = 0, MinBytes = 0 };

    public static TheoryData<string> Cases => CorpusCase.Ids();

    /// <summary>Cases with a retention label whose holder is a field.</summary>
    public static TheoryData<string> HeldCases => CorpusCase.Ids(static c => Held(c).Any());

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
        var heap = new HeapGraph(session.Runtime!, cancellationToken, session: session);
        RetainedReport retained = RetainedAnalysis.Measure(session.Summary, heap, All, Stopwatch.GetTimestamp(), cancellationToken);
        RetainedOwner owner = retained.Owners!.Items.First(o => o.Parent is not null);
        long objects = Subtree(retained.Owners.Items, owner).Sum(o => o.ObjectCount);

        WhatIfReport report = WhatIfAnalysis.Measure(session.Summary, heap, [new HeapCut(HeapCutKind.Owner, owner.Signature)], All, Stopwatch.GetTimestamp(), cancellationToken);

        Assert.True(report.Freed!.Bytes >= owner.RetainedBytes, $"{report.Freed.Bytes} freed, {owner.RetainedBytes} retained");
        Assert.True(report.Freed.Objects >= objects, $"{report.Freed.Objects} freed, {objects} in the owner");
        Assert.Equal(ReachedOnlyThrough(heap, owner.Signature, cancellationToken), [.. report.Freed.Types.Items.OrderBy(t => t.Type, StringComparer.Ordinal)]);
    }

    /// <summary>
    /// Removing the holder a retention label names frees the objects of the type it names, unless the case names another
    /// holder that keeps them. When the label names several, such as two events, only removing all of them does. A job in
    /// use holds its registration, and through it the token's source, so the jobs in use are removed too. When other
    /// collections hold them too, they stay alive until all of those let go: then removing every collection that the
    /// finding matching the label names does, once no thread's stack holds them either, as the finding counts them. Threads
    /// that use what the holder holds can keep it alive too, and then removing the holder has to free more than their stacks.
    /// </summary>
    [Theory]
    [MemberData(nameof(HeldCases))]
    public void Cutting_the_labelled_holder_frees_the_labelled_type(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = Open(id);
        RetainedReport retained = RetainedAnalysis.Measure(session, All, TestContext.Current.CancellationToken);
        HashSet<string> roots = [.. retained.Roots!.Items.Select(r => r.Name)];
        AnalysisReport? analysis = null;
        HashSet<string> shared =
        [
            .. (corpusCase.Facts["subscriptions"]?.AsArray() ?? []).Where(static s => s!["alsoHeldBy"] is not null).Select(static s => s!["type"]!.GetValue<string>()),
        ];

        foreach ((LabelledFinding label, string[] holders, string type) in Held(corpusCase))
        {
            // Up to .NET 8 the static fields of a generic type are not read, so the dump shows no field to cut.
            if (corpusCase.RuntimeMajorVersion < 9 && holders.Any(static h => h[..h.LastIndexOf('.')].EndsWith('>')))
            {
                continue;
            }

            bool alone = !corpusCase.Facts.ContainsKey("alsoHeldBy") && !corpusCase.Facts.ContainsKey("heldByHandles") && !shared.Contains(type);
            List<HeapCut> cuts = [.. holders.Select(holder => Cut(roots, holder))];
            if (cuts.Count > 1)
            {
                Assert.All(cuts, left => Assert.DoesNotContain(
                    WhatIfAnalysis.Measure(session, [.. cuts.Where(c => c != left)], All, TestContext.Current.CancellationToken).Freed!.Types.Items,
                    t => t.Type == type));
            }

            if (corpusCase.Facts["runningJobs"]?.GetValue<string>() is { } running)
            {
                cuts.Add(Cut(roots, running));
            }

            WhatIfReport report = WhatIfAnalysis.Measure(session, cuts, All, TestContext.Current.CancellationToken);
            bool freesType = report.Freed!.Types.Items.Any(t => t.Type == type);
            if (alone && !freesType)
            {
                if (!corpusCase.Facts.ContainsKey("usedByThreads"))
                {
                    // Where another rule reports the field, or this one by itself, only a stack can hold the objects too.
                    analysis ??= Analyze(corpusCase, "DM0101");
                    if (analysis.Findings.SingleOrDefault(label.IsMatchedBy) is { } together && HoldsWithOthers(together))
                    {
                        cuts = [.. Fields(together).Select(field => Cut(roots, field))];
                    }
                }

                HeapCut[] stacks = [.. retained.Roots.Items.Where(r => r.Kind == RootKind.Stack).Select(r => r.Name).Distinct().Select(name => new HeapCut(HeapCutKind.Root, name))];
                cuts = [.. cuts, .. stacks];
                report = WhatIfAnalysis.Measure(session, cuts, All, TestContext.Current.CancellationToken);
                long byStacks = stacks.Length == 0 ? 0 : WhatIfAnalysis.Measure(session, stacks, All, TestContext.Current.CancellationToken).Freed!.Types.Items.Where(t => t.Type == type).Sum(t => t.Bytes);
                freesType = report.Freed!.Types.Items.Where(t => t.Type == type).Sum(t => t.Bytes) > byStacks;
            }

            // When the case names another holder of what the field holds, cutting the field alone frees none of it.
            Assert.True(freesType == alone, $"{string.Join(", ", cuts)} frees {string.Join(", ", report.Freed!.Types.Items.Take(5).Select(t => t.Type))}: {type} {(alone ? "missing" : "freed")}");
        }
    }

    /// <summary>
    /// Removing the collections a growth finding names frees at least what it says they keep alive, and exactly that when
    /// it names one collection that a root holds itself, not one inside another. When it names other collections that
    /// hold the items too, removing the collection alone frees less. Threads' stacks hold what a running method uses, and
    /// their scan also reads values left from earlier work, so what the collections keep alive with others is counted
    /// once no stack holds any of it: what cutting every stack too frees, less what cutting the stacks alone does.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void Cutting_the_collections_a_growth_finding_names_frees_what_it_claims(string id)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var corpusCase = CorpusCase.Load(id);
        AnalysisReport analysis = Analyze(corpusCase, "DM0101");
        Assert.SkipWhen(analysis.Findings.Count == 0, "No collection only grows.");
        using DumpSession session = Open(id);
        var heap = new HeapGraph(session.Runtime!, cancellationToken, session: session);
        HashSet<string> roots = [.. heap.RootReferences.Select(r => r.Name)];
        string[] stacks;
        using (ReferenceGraph graph = ReferenceGraph.Build(heap, cancellationToken))
        {
            stacks = [.. graph.Roots.Where(r => r.Kind == RootKind.Stack).Select(r => r.Name)];
        }

        long Freed(params string[] fields) => WhatIfAnalysis.Measure(session.Summary, heap, [.. fields.Select(field => Cut(roots, field))], All, Stopwatch.GetTimestamp(), cancellationToken).Freed!.Bytes;
        long heldByStacks = stacks.Length == 0 ? 0 : Freed(stacks);
        long FreedOnceStacksLetGo(params string[] fields) => Freed([.. fields, .. stacks]) - heldByStacks;

        // A variable of a method that holds a collection is no field to cut.
        foreach (Finding growth in analysis.Findings.Where(static g => Fields(g).Any()))
        {
            long claimed = (long)growth.EvidenceIds.Select(e => analysis.Evidence[e]).OfType<CounterEvidence>().Single(c => c.Name == "retained-bytes").Value;
            string[] fields = [.. Fields(growth)];
            long freed = FreedOnceStacksLetGo(fields);
            Assert.True(freed >= claimed, $"Cutting {string.Join(", ", fields)} and every stack frees {freed:N0} bytes more than the stacks alone, less than the {claimed:N0} that {growth.Id} claims.");
            if (!HoldsWithOthers(growth))
            {
                // What the collection keeps alive by itself, or, when a stack also holds some of it, what it keeps alive
                // once the stacks let go.
                bool held = roots.Contains(fields[0]) && growth.Message.Arguments[0].Text == fields[0];
                Assert.True(!held || Freed(fields[0]) == claimed || freed == claimed, $"Cutting {fields[0]} frees {Freed(fields[0]):N0} bytes, and {freed:N0} once the stacks let go, not the {claimed:N0} that {growth.Id} claims.");
                continue;
            }

            string collection = growth.Message.Arguments[0].Text;
            long alone = FreedOnceStacksLetGo(collection);
            Assert.True(alone < claimed, $"Cutting {collection} alone frees {alone:N0} bytes once the stacks let go, as much as the {claimed:N0} that {growth.Id} says it keeps alive with others.");

            // The index's own arrays are all that the scenario's index keeps alive by itself, and the finding counts the
            // rest, which a thread's stack holds too through the node of one item.
            if (corpusCase.Facts["index"]?.GetValue<string>() is { } index && corpusCase.Facts["recency"]?.GetValue<string>() is { } recency)
            {
                Assert.Equal(FreedOnceStacksLetGo(recency, index) - FreedOnceStacksLetGo(index), claimed);
            }
        }
    }

    private static AnalysisReport Analyze(CorpusCase corpusCase, string ruleId) =>
        AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { RuleIds = new HashSet<string> { ruleId } }, TestContext.Current.CancellationToken);

    // A DM0101 finding about a collection whose items other collections hold too says so in its template.
    private static bool HoldsWithOthers(Finding growth) =>
        growth.RuleId == "DM0101" && Regex.IsMatch(growth.Message.Template, "also holds? them");

    private static IEnumerable<string> Fields(Finding finding) => finding.Subjects.Where(s => s.Kind == SubjectKind.Field).Select(s => s.Id);

    private static HeapCut Cut(HashSet<string> roots, string field) =>
        roots.Contains(field) ? new HeapCut(HeapCutKind.Root, field) : new HeapCut(HeapCutKind.Field, field);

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
            .GroupBy(node => graph.Type(node)?.DisplayName ?? HeapGraph.UnknownType, StringComparer.Ordinal)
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

    // The field and type subjects of each expected retention label that names both. A field of the type itself is a part of
    // what the others hold, not another holder of it.
    private static IEnumerable<(LabelledFinding Label, string[] Holders, string Type)> Held(CorpusCase corpusCase) =>
        from label in corpusCase.Expected
        where label.Problem is "memory-leak" or "memory-growth" or "large-retention"
        from type in label.Subjects.Where(s => s.Kind == SubjectKind.Type)
        let fields = label.Subjects.Where(s => s.Kind == SubjectKind.Field && !s.Id.StartsWith($"{type.Id}.", StringComparison.Ordinal)).Select(s => s.Id).ToArray()
        where fields.Length > 0
        select (label, fields, type.Id);
}
