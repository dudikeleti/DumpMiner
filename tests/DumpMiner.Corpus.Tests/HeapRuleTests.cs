// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>Checks the heap index and the rules that read the heap against the labels and facts of every corpus dump.</summary>
public sealed class HeapRuleTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Heap_rules_report_only_labelled_problems(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        string[] heapRules = ["DM0100", "DM0101", "DM0102", "DM0103", "DM0104"];

        var report = AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { RuleIds = heapRules.ToHashSet() }, TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisStatus.Complete, report.Status);
        Assert.Equal(heapRules, report.Rules.Select(r => r.RuleId).Order());
        var problems = report.Rules.Select(r => r.Problem).ToHashSet();
        var expected = corpusCase.Expected.Where(f => problems.Contains(f.Problem)).ToList();
        var allowed = corpusCase.Expected.Concat(corpusCase.Tolerated).Where(f => problems.Contains(f.Problem)).ToList();
        Assert.All(report.Findings, finding => Assert.Contains(allowed, label => label.IsMatchedBy(finding)));
        Assert.All(expected, label => Assert.Contains(report.Findings, label.IsMatchedBy));
        Assert.All(report.Rules, run => Assert.Equal(run.FindingIds.Count > 0 ? RuleOutcome.Found : RuleOutcome.RuledOut, run.Outcome));
        AssertHeapMeasurements(corpusCase, report);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_finalizer_backlog_is_linked_to_the_blocked_finalizer_that_explains_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (!corpusCase.Facts.ContainsKey("minimumQueued"))
        {
            return;
        }

        var report = new AnalysisRunner([new BlockedFinalizerStub(), new FinalizerBacklogRule()]).Analyze(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);

        Finding blocked = Assert.Single(report.Findings, f => f.RuleId == BlockedFinalizerStub.Id);
        Finding backlog = Assert.Single(report.Findings, f => f.RuleId == "DM0103");
        Assert.Equal(FindingRole.Mechanism, backlog.Role);
        CausalLink link = Assert.Single(report.Links);
        Assert.Equal((blocked.Id, backlog.Id, CausalRelation.Causes), (link.From, link.To, link.Relation));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void An_out_of_memory_crash_is_linked_to_the_fragmentation_that_contributed_to_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        if (!corpusCase.Facts.ContainsKey("heapHardLimit"))
        {
            return;
        }

        var report = AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { RuleIds = new HashSet<string> { "DM0002", "DM0104" } }, TestContext.Current.CancellationToken);

        Finding crash = Assert.Single(report.Findings, f => f.RuleId == "DM0002");
        Finding fragmentation = Assert.Single(report.Findings, f => f.RuleId == "DM0104");
        Assert.Equal(Severity.High, fragmentation.Severity);
        CausalLink link = Assert.Single(report.Links);
        Assert.Equal((fragmentation.Id, crash.Id, CausalRelation.ContributesTo), (link.From, link.To, link.Relation));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_heap_index_scans_every_thread_stack(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);

        var heap = new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken);

        Assert.True(
            heap.UnscannedThreads.Count == 0,
            $"Not scanned: {string.Join(", ", heap.UnscannedThreads.Select(static t => $"thread {t.ManagedThreadId} (OS {t.OSThreadId}, state {t.State})"))}; exited: {heap.ExitedThreads}");
        Assert.Contains(heap.Roots, static r => r.Kind == RootKind.Stack);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_static_root_alone_retains_what_the_scenario_built(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        JsonObject facts = corpusCase.Facts;
        long built = facts switch
        {
            _ when facts["leakedCount"] is { } count => count.GetValue<long>() * facts["bytesPerInstanceAtLeast"]!.GetValue<long>(),
            _ when (facts["capacity"] ?? facts["minimumCount"]) is { } count => count.GetValue<long>() * facts["arrayBytes"]!.GetValue<long>(),
            _ => 0,
        };
        if (built == 0)
        {
            return;
        }

        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);
        var heap = new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken);

        string name = (facts["root"] ?? facts["retainedBy"])!.GetValue<string>();
        HeapRoot root = Assert.Single(heap.Roots, r => r.Kind == RootKind.StaticField && r.Name == name);
        Assert.True(heap.HasSingleReferrer(root.Object), $"{name} looks shared");
        Assert.InRange(heap.RetainedBytes(root.Object), built, heap.LiveBytes);
    }

    // The labels only tolerate large-retention and finalizer-backlog, and say nothing of sizes and counts, so the
    // numbers are checked against what each scenario built.
    private static void AssertHeapMeasurements(CorpusCase corpusCase, AnalysisReport report)
    {
        JsonObject facts = corpusCase.Facts;
        double Counter(Finding finding, string name) =>
            finding.EvidenceIds.Select(id => report.Evidence[id]).OfType<CounterEvidence>().Single(c => c.Name == name).Value;
        Finding Single(string ruleId, string subject) =>
            Assert.Single(report.Findings, f => f.RuleId == ruleId && f.Subjects.Any(s => s.Id == subject));
        long Fact(string name) => facts[name]!.GetValue<long>();
        IReadOnlyList<string> Cited(string ruleId) => report.Rules.Single(r => r.RuleId == ruleId).FindingIds;
        bool Has(params string[] names) => names.All(facts.ContainsKey);

        if (Has("leakedType", "leakedCount", "bytesPerInstanceAtLeast"))
        {
            Finding leak = Single("DM0100", facts["leakedType"]!.GetValue<string>());
            // A stale address of a subscriber or of its handler left on any stack makes it look shared, so the count
            // can only fall short. One dump of 20,000 had 17 of them, in adjacent words on the idle finalizer's stack.
            long leaked = Fact("leakedCount");
            Assert.InRange(Counter(leak, "subscribers-referenced-only-by-event"), leaked - leaked / 200, leaked);
            Assert.True(Counter(leak, "retained-bytes") >= leaked * Fact("bytesPerInstanceAtLeast"));
            Assert.Equal([leak.Id], Cited("DM0102"));
        }

        if (Has("retainedBy", "minimumCount", "arrayBytes"))
        {
            Finding growth = Single("DM0101", facts["retainedBy"]!.GetValue<string>());
            Assert.True(Counter(growth, "collection-items") >= Fact("minimumCount"));
            Assert.True(Counter(growth, "retained-bytes") >= Fact("minimumCount") * Fact("arrayBytes"));
            Assert.Equal([growth.Id], Cited("DM0102"));
        }

        if (Has("retainedBy", "entryCount"))
        {
            Assert.Equal(Fact("entryCount"), Counter(Single("DM0101", facts["retainedBy"]!.GetValue<string>()), "collection-items"));
        }

        if (Has("retainedBy", "capacity", "arrayBytes"))
        {
            Finding retention = Single("DM0102", facts["retainedBy"]!.GetValue<string>());
            Assert.True(Counter(retention, "retained-bytes") >= Fact("capacity") * Fact("arrayBytes"));
        }

        if (Has("documents", "uploadBytes") && report.Findings.SingleOrDefault(f => f.RuleId == "DM0104") is { } fragmentation)
        {
            Assert.Equal(Fact("documents"), Counter(fragmentation, "loh-holes"));
            Assert.Equal(Fact("documents"), Counter(fragmentation, "objects-between-holes"));
            Assert.True(Counter(fragmentation, "loh-free-bytes") >= Fact("uploadBytes"));
            double pinned = fragmentation.EvidenceIds.Select(id => report.Evidence[id]).OfType<CounterEvidence>().SingleOrDefault(c => c.Name == "pinned-objects-between-holes")?.Value ?? 0;
            long thumbnails = Has("heapHardLimit") ? Fact("documents") : 0;
            Assert.InRange(pinned, thumbnails, thumbnails + RuntimeLargeObjectPins(corpusCase));

            Assert.Equal(Has("heapHardLimit") ? Confidence.High : Confidence.Medium, fragmentation.Confidence);
        }

        if (Has("minimumQueued"))
        {
            Assert.True(Counter(Assert.Single(report.Findings, f => f.RuleId == "DM0103"), "finalization-queue-length") >= Fact("minimumQueued"));
        }
    }


    /// <summary>
    /// .NET Framework keeps the references of static fields in object arrays on the large object heap, pinned by a
    /// handle, and the scenario's own setup can put one next to a hole. .NET puts them on the pinned object heap.
    /// </summary>
    private static int RuntimeLargeObjectPins(CorpusCase corpusCase)
    {
        if (!corpusCase.IsNetFramework)
        {
            return 0;
        }

        using var session = DumpSession.Open(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);
        ClrHeap heap = session.Runtime!.Heap;
        var pins = session.Runtime.EnumerateHandles()
            .Where(h => h.IsPinned && heap.GetSegmentByAddress(h.Object.Address) is { Kind: GCSegmentKind.Large } && h.Object.Type?.Name != "System.Byte[]")
            .Select(h => h.Object.Type?.Name)
            .ToList();
        Assert.All(pins, type => Assert.Equal("System.Object[]", type));
        return pins.Count;
    }
    private sealed class BlockedFinalizerStub : IRule
    {
        public const string Id = "DM0005";

        public RuleDescriptor Descriptor { get; } = new()
        {
            Id = Id,
            Title = "Blocked finalizer (test stub)",
            Problem = "blocked-finalizer",
            Cost = RuleCost.Stacks,
            HeapAccess = HeapAccess.None,
            Description = "Always reports a blocked finalizer thread.",
            MessageFormat = CompositeFormat.Parse("The finalizer thread is blocked."),
        };

        public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken) =>
            new Detected([context.CreateFinding(FindingRole.Cause, Severity.High, Confidence.High, [], [], [])]);
    }
}
