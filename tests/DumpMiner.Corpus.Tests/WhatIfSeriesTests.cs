// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Evaluation;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Checks what-if predictions against the dump a series took after its fix, and how cuts combine, on the last dump
/// before the fix.
/// </summary>
public sealed class WhatIfSeriesTests
{
    private const string EventSeries = "event-subscriber-growth";
    private const string OpenTiles = "DumpMiner.Corpus.Scenarios.Dashboards.Board.Open";

    private static readonly RetainedOptions All = new() { Top = 0, MinBytes = 0 };

    public static TheoryData<string> IdsWithFix => SeriesCorpusCase.Ids(withFix: true);

    /// <summary>
    /// Detaching the owner of the leaked objects predicts, type by type, what the fixed process still holds: every type
    /// the cut frees has the count of the dump after the fix.
    /// </summary>
    [Theory]
    [MemberData(nameof(IdsWithFix))]
    public void Detaching_the_leaked_owner_predicts_the_counts_after_the_fix(string id)
    {
        var series = SeriesCorpusCase.Load(id);
        (string holder, string leaked) = Leak(series);
        using DumpSession session = Open(series.StepPaths[^1]);
        RetainedReport retained = RetainedAnalysis.Measure(session, All, TestContext.Current.CancellationToken);
        RetainedOwner owner = Assert.Single(retained.Owners!.Items, o => o.Root.Name == holder && o.Steps[^1].Type == leaked);

        WhatIfReport report = WhatIfAnalysis.Measure(session, [Cut($"owner:{owner.Signature}")], All, TestContext.Current.CancellationToken);

        LiveHeap before = Census(series.StepPaths[^1]);
        LiveHeap after = Census(series.AfterFixPath!);
        Assert.Equal(before.Objects, report.Before!.LiveObjects);
        Assert.Contains(report.Freed!.Types.Items, t => t.Type == leaked);
        Assert.All(report.Freed.Types.Items, type =>
            Assert.Equal(after.Types.GetValueOrDefault(type.Type).Count, before.Types[type.Type].Count - type.Objects));
    }

    /// <summary>
    /// Cutting the root that holds the leak predicts the heap after the fix: the leaked type's count exactly, and the live
    /// bytes within 1% of the heap before it. The cut frees more than the fix, which keeps the holder and what it holds
    /// for the objects that stay.
    /// </summary>
    [Theory]
    [MemberData(nameof(IdsWithFix))]
    public void Cutting_the_holder_predicts_the_heap_after_the_fix(string id)
    {
        var series = SeriesCorpusCase.Load(id);
        (string holder, string leaked) = Leak(series);
        using DumpSession session = Open(series.StepPaths[^1]);

        WhatIfReport report = WhatIfAnalysis.Measure(session, [Cut($"root:{holder}")], All, TestContext.Current.CancellationToken);

        LiveHeap before = Census(series.StepPaths[^1]);
        LiveHeap after = Census(series.AfterFixPath!);
        Assert.Equal(new HeapTotals(before.Objects, before.Bytes), report.Before);
        Assert.Equal(after.Types[leaked].Count, before.Types[leaked].Count - report.Freed!.Types.Items.Single(t => t.Type == leaked).Objects);
        Assert.InRange(report.After!.LiveBytes - after.Bytes, -before.Bytes / 100, before.Bytes / 100);
    }

    /// <summary>
    /// Memory that two holders share is freed only when both let go: the open tiles are held by the board and by their
    /// handlers in the event.
    /// </summary>
    [Theory]
    [MemberData(nameof(IdsWithFix))]
    public void Shared_objects_are_freed_only_by_cutting_every_holder(string id)
    {
        var series = SeriesCorpusCase.Load(id);
        Assert.SkipUnless(series.Name == EventSeries, $"Only the {EventSeries} series has a board that shares its tiles.");
        (string holder, string leaked) = Leak(series);
        using DumpSession session = Open(series.StepPaths[^1]);
        int open = series.Facts(series.StepPaths.Count)["openTiles"]!.GetValue<int>();
        int closed = series.Facts(series.StepPaths.Count)["closedTiles"]!.GetValue<int>();

        WhatIfReport handlers = WhatIfAnalysis.Measure(session, [Cut($"root:{holder}")], All, TestContext.Current.CancellationToken);
        WhatIfReport board = WhatIfAnalysis.Measure(session, [Cut($"root:{OpenTiles}")], All, TestContext.Current.CancellationToken);
        WhatIfReport both = WhatIfAnalysis.Measure(session, [Cut($"root:{holder}"), Cut($"root:{OpenTiles}")], All, TestContext.Current.CancellationToken);

        Assert.Equal(closed, Freed(handlers, leaked));
        Assert.Equal(0, Freed(board, leaked));
        Assert.Equal(open + closed, Freed(both, leaked));
        Assert.True(both.Freed!.Bytes > handlers.Freed!.Bytes + board.Freed!.Bytes, $"{both.Freed.Bytes} <= {handlers.Freed.Bytes} + {board.Freed.Bytes}");
        Assert.Equal([1, 1], both.Cuts.Select(c => c.MatchedReferences));
    }

    /// <summary>
    /// Cuts that name the same references remove them once, and each counts them: a field named by a derived type and
    /// by the base type that declares it (which also names it in the other delegates), and an owner inside another.
    /// </summary>
    [Theory]
    [MemberData(nameof(IdsWithFix))]
    public void Cuts_that_name_the_same_references_remove_them_once(string id)
    {
        var series = SeriesCorpusCase.Load(id);
        Assert.SkipUnless(series.Name == EventSeries, $"Only the {EventSeries} series keeps objects behind event handlers.");
        (string holder, string leaked) = Leak(series);
        using DumpSession session = Open(series.StepPaths[^1]);
        RetainedReport retained = RetainedAnalysis.Measure(session, All, TestContext.Current.CancellationToken);
        RetainedOwner tiles = Assert.Single(retained.Owners!.Items, o => o.Root.Name == holder && o.Steps[^1].Type == leaked);
        RetainedOwner handlers = retained.Owners.Items.Single(o => o.Signature == tiles.Parent);

        WhatIfReport derived = WhatIfAnalysis.Measure(session, [Cut("field:System.EventHandler<System.String>._target")], All, TestContext.Current.CancellationToken);
        WhatIfReport declared = WhatIfAnalysis.Measure(session, [Cut("field:System.Delegate._target")], All, TestContext.Current.CancellationToken);
        WhatIfReport fields = WhatIfAnalysis.Measure(session, [Cut("field:System.EventHandler<System.String>._target"), Cut("field:System.Delegate._target")], All, TestContext.Current.CancellationToken);
        WhatIfReport outer = WhatIfAnalysis.Measure(session, [Cut($"owner:{handlers.Signature}")], All, TestContext.Current.CancellationToken);
        WhatIfReport inner = WhatIfAnalysis.Measure(session, [Cut($"owner:{tiles.Signature}")], All, TestContext.Current.CancellationToken);
        WhatIfReport owners = WhatIfAnalysis.Measure(session, [Cut($"owner:{handlers.Signature}"), Cut($"owner:{tiles.Signature}")], All, TestContext.Current.CancellationToken);

        Assert.Equal(tiles.ObjectCount, Freed(derived, leaked));
        Assert.Equal(Freed(declared), Freed(fields));
        Assert.InRange(derived.Cuts[0].MatchedReferences!.Value, 1, declared.Cuts[0].MatchedReferences!.Value);
        Assert.Equal([derived.Cuts[0].MatchedReferences, declared.Cuts[0].MatchedReferences], fields.Cuts.Select(c => c.MatchedReferences));
        Assert.Equal(Freed(outer), Freed(owners));
        Assert.Equal([outer.Cuts[0].MatchedReferences, inner.Cuts[0].MatchedReferences], owners.Cuts.Select(c => c.MatchedReferences));
    }

    [Theory]
    [MemberData(nameof(IdsWithFix))]
    public void A_field_that_holds_no_reference_matches_nothing(string id)
    {
        var series = SeriesCorpusCase.Load(id);
        (_, string leaked) = Leak(series);
        using DumpSession session = Open(series.StepPaths[^1]);
        HeapCut isClosed = Cut($"field:{leaked}.IsClosed");

        var error = Assert.Throws<UnmatchedCutException>(() => WhatIfAnalysis.Measure(session, [Cut($"field:{leaked}._image"), isClosed], All, TestContext.Current.CancellationToken));

        Assert.Equal([isClosed], error.Cuts);
    }

    // The holder and the type of the series' leak, from its labels: a field and a type.
    private static (string Holder, string Type) Leak(SeriesCorpusCase series)
    {
        LabelledFinding grown = Assert.Single(series.Parsed.Grown);
        return (grown.Subjects.Single(s => s.Kind == SubjectKind.Field).Id, grown.Subjects.Single(s => s.Kind == SubjectKind.Type).Id);
    }

    private static (long Objects, long Bytes, string Types) Freed(WhatIfReport report) =>
        (report.Freed!.Objects, report.Freed.Bytes, string.Join("; ", report.Freed.Types.Items));

    private static long Freed(WhatIfReport report, string type) => report.Freed!.Types.Items.SingleOrDefault(t => t.Type == type)?.Objects ?? 0;

    private static HeapCut Cut(string text) => HeapCut.TryParse(text, out HeapCut? cut, out string? error) ? cut : throw new ArgumentException(error);

    private static DumpSession Open(string path) => DumpSession.Open(path, new DumpOpenOptions(), TestContext.Current.CancellationToken);

    private static LiveHeap Census(string path) =>
        HeapCensus.Take(path, new DumpOpenOptions(), TestContext.Current.CancellationToken).Heap ?? throw new InvalidOperationException($"{path} has no heap.");
}
