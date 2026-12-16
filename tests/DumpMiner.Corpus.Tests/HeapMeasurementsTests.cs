// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Engine;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Checks that the measurements the engine keeps for a dump share walks of its heap and give what each measures alone,
/// on corpus dumps whose owners are of different kinds: a static field, an event, a thread-static field, and locks.
/// </summary>
public sealed class HeapMeasurementsTests
{
    private static readonly string[] Picked = ["dictionary-cache.net11.0", "event-handler-leak.net10.0", "thread-static-cache.net11.0", "deadlock.net11.0"];

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (string id in CorpusCase.Ids().Select(row => row.Data).Where(id => Picked.Contains(id)))
        {
            data.Add(id);
        }

        if (data.Count == 0)
        {
            data.Add(CorpusCase.NoCorpus);
        }

        return data;
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_retained_measurement_with_no_minimum_serves_the_types_and_the_census_with_owners(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        var heap = new HeapMeasurements(session);

        RetainedReport all = heap.Retained(new RetainedOptions { Top = 0, MinBytes = 0 }, Cancellation);
        RetainedReport page = heap.Retained(new RetainedOptions { Top = 3 }, Cancellation);
        TypeReport types = heap.Types(new TypeOptions { Top = 0 }, Cancellation);
        HeapCensus withOwners = heap.Census(owners: true, Cancellation);
        HeapCensus typesOnly = heap.Census(owners: false, Cancellation);

        Assert.Equal(1, heap.Walks);
        HeapCensus expected = HeapCensus.Take(session, owners: true, Cancellation);
        Assert.NotNull(expected.Heap?.Owners);
        Assert.Equal(Wire(RetainedAnalysis.Measure(session, new RetainedOptions { Top = 0, MinBytes = 0 }, Cancellation) with { Timing = all.Timing }), Wire(all));
        Assert.Equal(Wire(RetainedAnalysis.Measure(session, new RetainedOptions { Top = 3 }, Cancellation) with { Timing = page.Timing }), Wire(page));
        Assert.Equal(Wire(TypeCensus.Take(session, Cancellation).Report(new TypeOptions { Top = 0 }) with { Timing = types.Timing }), Wire(types));
        Assert.Equal(Wire(expected with { ElapsedMs = withOwners.ElapsedMs }), Wire(withOwners));
        Assert.Equal(Wire(expected with { ElapsedMs = typesOnly.ElapsedMs, Heap = expected.Heap with { Owners = null } }), Wire(typesOnly));

        // The types and the census without owners are the count of the retained measurement's walk, and the census's
        // owners come from the measurement itself: so do their times.
        Assert.Equal(((long)types.Timing.TotalMs, (long)all.Timing.TotalMs), (typesOnly.ElapsedMs, withOwners.ElapsedMs));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_census_with_owners_serves_the_types_and_the_retained_reports_of_the_default_minimum(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        var heap = new HeapMeasurements(session);

        heap.Census(owners: true, Cancellation);
        RetainedReport page = heap.Retained(new RetainedOptions { Top = 5 }, Cancellation);
        RetainedReport larger = heap.Retained(new RetainedOptions { Top = 0, MinBytes = 4 * RetainedOptions.DefaultMinBytes }, Cancellation);
        TypeReport types = heap.Types(new TypeOptions { Top = 10 }, Cancellation);

        Assert.Equal(1, heap.Walks);
        Assert.Equal(Wire(RetainedAnalysis.Measure(session, new RetainedOptions { Top = 5 }, Cancellation) with { Timing = page.Timing }), Wire(page));
        Assert.Equal(Wire(RetainedAnalysis.Measure(session, new RetainedOptions { Top = 0, MinBytes = 4 * RetainedOptions.DefaultMinBytes }, Cancellation) with { Timing = larger.Timing }), Wire(larger));
        Assert.Equal(Wire(TypeCensus.Take(session, Cancellation).Report(new TypeOptions { Top = 10 }) with { Timing = types.Timing }), Wire(types));

        // A smaller minimum than the one kept lists again from the kept dominators, without a walk.
        RetainedReport smaller = heap.Retained(new RetainedOptions { Top = 1, MinBytes = RetainedOptions.DefaultMinBytes / 2 }, Cancellation);
        Assert.Equal(1, heap.Walks);
        Assert.Equal(Wire(RetainedAnalysis.Measure(session, new RetainedOptions { Top = 1, MinBytes = RetainedOptions.DefaultMinBytes / 2 }, Cancellation) with { Timing = smaller.Timing }), Wire(smaller));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Types_counted_once_serve_a_census_without_owners_and_owners_walk_once_more(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        var heap = new HeapMeasurements(session);

        ObjectListReport strings = heap.Objects(new ObjectListOptions { Type = "System.String", Top = 1 }, Cancellation);
        heap.Objects(new ObjectListOptions { Type = "System.String", Skip = 1, Top = 1 }, Cancellation);
        TypeReport types = heap.Types(new TypeOptions(), Cancellation);
        HeapCensus typesOnly = heap.Census(owners: false, Cancellation);

        Assert.Equal(1, heap.Walks);
        Assert.Equal(strings.Heap, types.Heap);
        Assert.Equal(Wire(TypeCensus.Take(session, Cancellation).Report(new TypeOptions()) with { Timing = types.Timing }), Wire(types));
        Assert.Equal(Wire(HeapCensus.Take(session, owners: false, Cancellation) with { ElapsedMs = typesOnly.ElapsedMs }), Wire(typesOnly));

        // Owners need the marked heap, which the objects' walk does not keep, so they walk again, once: the retained
        // report of the default minimum comes with them. The census without owners stays the first count, and another type's objects walk again.
        HeapCensus withOwners = heap.Census(owners: true, Cancellation);
        heap.Retained(new RetainedOptions(), Cancellation);
        Assert.NotNull(withOwners.Heap?.Owners);
        Assert.Equal(Wire(typesOnly), Wire(heap.Census(owners: false, Cancellation)));
        Assert.Equal(2, heap.Walks);
        heap.Objects(new ObjectListOptions { Type = "System.Object" }, Cancellation);
        Assert.Equal(3, heap.Walks);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_dominator_tree_kept_for_objects_serves_the_types_and_the_retained_reports(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        using var heap = new HeapMeasurements(session);

        HeapDominators dominators = heap.Dominators(Cancellation);
        Assert.Same(dominators, heap.Dominators(Cancellation));
        RetainedReport page = heap.Retained(new RetainedOptions { Top = 5 }, Cancellation);
        RetainedReport all = heap.Retained(new RetainedOptions { Top = 0, MinBytes = 0 }, Cancellation);
        TypeReport types = heap.Types(new TypeOptions { Top = 10 }, Cancellation);

        Assert.Equal(1, heap.Walks);
        Assert.Equal(Wire(RetainedAnalysis.Measure(session, new RetainedOptions { Top = 5 }, Cancellation) with { Timing = page.Timing }), Wire(page));
        Assert.Equal(Wire(RetainedAnalysis.Measure(session, new RetainedOptions { Top = 0, MinBytes = 0 }, Cancellation) with { Timing = all.Timing }), Wire(all));
        Assert.Equal(Wire(TypeCensus.Take(session, Cancellation).Report(new TypeOptions { Top = 10 }) with { Timing = types.Timing }), Wire(types));

        // The engine reads an object's retained size from the kept tree: the same as measuring for that object alone.
        ulong address = session.Runtime!.Heap.EnumerateObjects().First(o => o.IsValid && !o.IsFree && dominators.Graph.NodeOf(o.Address) >= 0).Address;
        ObjectReport kept = ObjectReport.Read(session, address, new ObjectOptions { Retained = true }, () => heap.Dominators(Cancellation), Cancellation);
        ObjectReport alone = ObjectReport.Read(session, address, new ObjectOptions { Retained = true }, Cancellation);
        Assert.Equal(alone.Retained, kept.Retained);
        Assert.True(kept.Retained!.Live);
        Assert.Equal(1, heap.Walks);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_census_with_owners_keeps_a_retained_measurement_only_when_none_with_the_default_minimum_or_less_is_kept(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);

        // A smaller minimum is kept: the census, measured from the same dominators, does not replace it.
        using var smaller = new HeapMeasurements(session);
        RetainedReport first = smaller.Retained(new RetainedOptions { Top = 0, MinBytes = RetainedOptions.DefaultMinBytes / 2 }, Cancellation);
        smaller.Census(owners: true, Cancellation);
        RetainedReport again = smaller.Retained(new RetainedOptions { Top = 0, MinBytes = RetainedOptions.DefaultMinBytes / 2 }, Cancellation);
        Assert.Equal((1, first.Timing), (smaller.Walks, again.Timing));

        // A larger minimum is replaced by the census's, which then serves the default minimum.
        using var larger = new HeapMeasurements(session);
        larger.Retained(new RetainedOptions { Top = 0, MinBytes = 4 * RetainedOptions.DefaultMinBytes }, Cancellation);
        larger.Census(owners: true, Cancellation);
        RetainedReport page = larger.Retained(new RetainedOptions(), Cancellation);
        Assert.Equal(1, larger.Walks);
        Assert.Equal(Wire(RetainedAnalysis.Measure(session, new RetainedOptions(), Cancellation) with { Timing = page.Timing }), Wire(page));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void An_analysis_marks_the_heap_once_for_the_types_retained_reports_roots_referrers_and_what_ifs_that_follow(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        using var heap = new HeapMeasurements(session);
        var runner = AnalysisRunner.CreateDefault();

        AnalysisReport shared = Report(runner.Run(session, heap, new AnalysisOptions(), Cancellation));
        TypeReport types = heap.Types(new TypeOptions { Top = 10 }, Cancellation);
        RetainedReport page = heap.Retained(new RetainedOptions { Top = 5, MinBytes = 0 }, Cancellation);
        ReferenceGraph graph = heap.Dominators(Cancellation).Graph;
        ulong address = graph.Address(graph.FirstObject + ((graph.NodeCount - graph.FirstObject) / 2));
        RootPathReport paths = heap.Roots(Cancellation).Find(address, new RootPathOptions { MaxPaths = 3 }, Cancellation);
        ReferrerReport referrers = heap.Roots(Cancellation).Referrers(address, new ReferrerOptions(), Cancellation);
        RetainedOwner owner = page.Owners!.Items[0];
        HeapCut[] cuts = [new HeapCut(HeapCutKind.Owner, owner.Signature)];
        WhatIfReport whatIf = heap.WhatIf(cuts, new RetainedOptions { Top = 3 }, Cancellation);

        Assert.Equal(1, heap.Walks);
        Assert.Equal(Wire(Report(runner.Run(session, new AnalysisOptions(), Cancellation)) with { Timing = shared.Timing }), Wire(shared));
        Assert.Equal(Wire(TypeCensus.Take(session, Cancellation).Report(new TypeOptions { Top = 10 }) with { Timing = types.Timing }), Wire(types));
        Assert.Equal(Wire(RetainedAnalysis.Measure(session, new RetainedOptions { Top = 5, MinBytes = 0 }, Cancellation) with { Timing = page.Timing }), Wire(page));
        using (RootIndex alone = RootIndex.Build(session, Cancellation))
        {
            Assert.Equal(Wire(alone.Find(address, new RootPathOptions { MaxPaths = 3 }, Cancellation)), Wire(paths));
            Assert.Equal(Wire(alone.Referrers(address, new ReferrerOptions(), Cancellation)), Wire(referrers));
        }

        Assert.Equal(Wire(WhatIfAnalysis.Measure(session, cuts, new RetainedOptions { Top = 3 }, Cancellation) with { Timing = whatIf.Timing }), Wire(whatIf));

        // The kept dominators are as the analysis left them: a second what-if gives the same.
        Assert.Equal(Wire(whatIf), Wire(heap.WhatIf(cuts, new RetainedOptions { Top = 3 }, Cancellation) with { Timing = whatIf.Timing }));
        Assert.Equal(1, heap.Walks);
    }

    [Fact]
    public void A_minidump_without_the_heap_is_not_walked()
    {
        var corpusCase = CorpusCase.Load(Cases().Select(row => row.Data).First());
        string? mini = corpusCase.Variants.FirstOrDefault(v => v.Type == "mini")?.Path;
        Assert.SkipWhen(mini is null, $"{corpusCase} has no minidump.");
        using var session = DumpSession.Open(mini, corpusCase.OpenOptions, Cancellation);
        var heap = new HeapMeasurements(session);

        TypeReport types = heap.Types(new TypeOptions(), Cancellation);
        ObjectListReport objects = heap.Objects(new ObjectListOptions { Type = "System.String" }, Cancellation);
        RetainedReport retained = heap.Retained(new RetainedOptions(), Cancellation);
        HeapCensus census = heap.Census(owners: true, Cancellation);

        Assert.Equal(0, heap.Walks);
        Assert.Equal(
            (OutcomeReason.HeapNotInDump, OutcomeReason.HeapNotInDump, OutcomeReason.HeapNotInDump, NotComparedReason.HeapNotInDump),
            (types.ReasonCode, objects.ReasonCode, retained.ReasonCode, census.Reason));
    }

    private static AnalysisReport Report(IEnumerable<AnalysisUpdate> updates) =>
        updates.Select(u => u.Value).OfType<AnalysisCompleted>().Single().Report;

    private static string Wire(AnalysisReport report) => JsonSerializer.Serialize(report, AnalysisJsonContext.Default.AnalysisReport);

    private static string Wire(RootPathReport report) => JsonSerializer.Serialize(report, AnalysisJsonContext.Default.RootPathReport);

    private static string Wire(ReferrerReport report) => JsonSerializer.Serialize(report, AnalysisJsonContext.Default.ReferrerReport);

    private static string Wire(WhatIfReport report) => JsonSerializer.Serialize(report, AnalysisJsonContext.Default.WhatIfReport);

    private static string Wire(TypeReport report) => JsonSerializer.Serialize(report, AnalysisJsonContext.Default.TypeReport);

    private static string Wire(RetainedReport report) => JsonSerializer.Serialize(report, AnalysisJsonContext.Default.RetainedReport);

    private static string Wire(HeapCensus census) => JsonSerializer.Serialize(census, EngineJsonContext.Default.HeapCensus);
}
