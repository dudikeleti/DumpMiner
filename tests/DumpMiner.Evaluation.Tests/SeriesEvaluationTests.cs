// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Evaluation;
using static DumpMiner.Tests.Evaluation.Build;

namespace DumpMiner.Tests.Evaluation;

public sealed class SeriesEvaluationTests
{
    private const string Widget = "Shop.Widget";

    [Fact]
    public void Series_cases_are_read_in_case_order_with_their_dump_paths()
    {
        using var corpus = new TempCorpus();
        corpus.AddSeries(Series("steady-state.net11.0", []));
        corpus.AddSeries(Series("event-growth.net11.0", [Expect("memory-leak", Subject.Type(Widget))], afterFix: true));
        corpus.Add(Labels("idle.net11.0", []));

        IReadOnlyList<SeriesCase> series = LabelledCorpus.ReadSeries(corpus.Root);

        Assert.Equal(["event-growth.net11.0", "steady-state.net11.0"], series.Select(s => s.Labels.Case));
        Assert.Equal(Path.Combine(series[0].Directory, "step3.dmp"), series[0].StepPaths[^1]);
        Assert.Equal(Path.Combine(series[0].Directory, "after-fix.dmp"), series[0].AfterFixPath);
        Assert.Null(series[1].AfterFixPath);
        Assert.Single(LabelledCorpus.Read(corpus.Root));
    }

    [Theory]
    [InlineData("{", "not a valid series labels file")]
    [InlineData("""{"schemaVersion":2,"case":"x","series":{"name":"x","problem":"none"},"steps":[],"afterFix":null,"grown":[],"dump":{"os":"linux"},"runtime":{"targetFramework":"net11.0","version":null}}""", "format version 2")]
    [InlineData("""{"schemaVersion":1,"case":"x","series":{"name":"x","problem":"none"},"steps":[{"file":"step1.dmp"}],"afterFix":null,"grown":[],"dump":{"os":"linux"},"runtime":{"targetFramework":"net11.0","version":null}}""", "1 steps")]
    public void Invalid_series_labels_are_rejected(string json, string message)
    {
        using var corpus = new TempCorpus();
        corpus.WriteSeriesLabels("x", json);

        var error = Assert.Throws<CorpusFormatException>(() => LabelledCorpus.ReadSeries(corpus.Root));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Growth_is_found_when_every_labelled_type_grows_and_ranked_among_the_growing_types()
    {
        using var corpus = new TempCorpus();
        SeriesCase leak = corpus.AddSeries(Series("event-growth.net11.0", [Expect("memory-leak", Subject.Type(Widget), Subject.Field("Shop.Feed.Changed"))]));
        SeriesCase missed = corpus.AddSeries(Series("collection-growth.net11.0", [Expect("memory-growth", Subject.Type("Shop.Entry"))]));
        var diffs = new Dictionary<string, DiffReport>
        {
            [leak.Labels.Case] = Diff(Change("System.Byte[]", growing: true), Change(Widget, growing: true)),
            [missed.Labels.Case] = Diff(Change("Shop.Entry", growing: false)),
        };

        EvaluationReport report = Evaluate([leak, missed], diffs);

        SeriesEvaluation series = report.Series!;
        Assert.Equal((2, 1, 0), (series.GrowthSeries, series.GrowthFound, series.LabelledFirst));
        GrowthResult found = Assert.Single(series.Results.Single(r => r.Case == leak.Labels.Case).Expected);
        Assert.Equal((2, true), (found.Rank, found.Found));
        GrowthResult notFound = Assert.Single(series.Results.Single(r => r.Case == missed.Labels.Case).Expected);
        Assert.Equal((null, false), (notFound.Rank, notFound.Found));
    }

    [Fact]
    public void A_trap_with_a_growing_type_is_a_false_positive()
    {
        using var corpus = new TempCorpus();
        SeriesCase clean = corpus.AddSeries(Series("steady-state.net11.0", []));
        SeriesCase flagged = corpus.AddSeries(Series("bounded-cache-warmup.net11.0", []));
        var diffs = new Dictionary<string, DiffReport>
        {
            [clean.Labels.Case] = Diff(Change("System.String", growing: false)),
            [flagged.Labels.Case] = Diff(Change("System.Byte[]", growing: true)),
        };

        SeriesEvaluation series = Evaluate([clean, flagged], diffs).Series!;

        Assert.Equal((2, 1), (series.TrapSeries, series.TrapsWithGrowth));
        Assert.Equal(["System.Byte[]"], series.Results.Single(r => r.Case == flagged.Labels.Case).GrowingTypes);
    }

    [Fact]
    public void The_labelled_type_that_gained_the_most_ranks_first()
    {
        using var corpus = new TempCorpus();
        SeriesCase leak = corpus.AddSeries(Series("event-growth.net11.0", [Expect("memory-leak", Subject.Type(Widget))]));

        SeriesEvaluation series = Evaluate([leak], new() { [leak.Labels.Case] = Diff(Change(Widget, growing: true), Change("System.Byte[]", growing: true)) }).Series!;

        Assert.Equal((1, 1), (series.GrowthFound, series.LabelledFirst));
    }

    [Fact]
    public void The_chain_that_holds_the_labelled_field_is_ranked_among_the_growing_chains()
    {
        using var corpus = new TempCorpus();
        SeriesCase byRoot = corpus.AddSeries(Series("event-growth.net11.0", [Expect("memory-leak", Subject.Type(Widget), Subject.Field("Shop.Feed.Changed"))]));
        SeriesCase byStep = corpus.AddSeries(Series("singleton-growth.net11.0", [Expect("memory-growth", Subject.Type(Widget), Subject.Field("Shop.Catalog._items"))]));
        var feed = new OwnerRoot(RootKind.StaticField, "Shop.Feed.Changed");
        var catalog = new OwnerRoot(RootKind.StaticField, "Shop.Catalog.Instance");
        var shared = new OwnerRoot(RootKind.Multiple, null);
        var diffs = new Dictionary<string, DiffReport>
        {
            [byRoot.Labels.Case] = WithOwners(
                Diff(Change(Widget, growing: true)),
                Owner("a", null, feed, growing: true, ("System.EventHandler", null)),
                Owner("b", "a", feed, growing: true, ("System.EventHandler", null), ("System.Object[]", "_invocationList")),
                Owner("c", null, shared, growing: false, ("System.String", null))),
            [byStep.Labels.Case] = WithOwners(
                Diff(Change(Widget, growing: true)),
                Owner("x", null, shared, growing: true, ("System.Byte[]", null)),
                Owner("d", null, catalog, growing: true, ("Shop.Catalog", null)),
                Owner("e", "d", catalog, growing: true, ("Shop.Catalog", null), ("System.Collections.Generic.List<Shop.Widget>", "_items"))),
        };

        SeriesEvaluation series = Evaluate([byRoot, byStep], diffs).Series!;

        Assert.Equal(1, Assert.Single(series.Results.Single(r => r.Case == byRoot.Labels.Case).Expected).OwnerRank);
        SeriesResult step = series.Results.Single(r => r.Case == byStep.Labels.Case);
        Assert.Equal(2, Assert.Single(step.Expected).OwnerRank);
        Assert.Equal(["several roots > System.Byte[]", "static field Shop.Catalog.Instance > Shop.Catalog"], step.GrowingOwners);
        Assert.Equal(1, series.LabelledOwnerFirst);
    }

    [Fact]
    public void A_field_held_by_two_chains_ranks_by_the_better_and_two_fields_by_the_worse()
    {
        using var corpus = new TempCorpus();
        SeriesCase twoChains = corpus.AddSeries(Series("event-growth.net11.0", [Expect("memory-leak", Subject.Type(Widget), Subject.Field("Shop.Feed.Changed"))]));
        SeriesCase twoFields = corpus.AddSeries(Series("feed-growth.net11.0", [Expect("memory-leak", Subject.Type(Widget), Subject.Field("Shop.Feed.Changed"), Subject.Field("Shop.Log.Entries"))]));
        var feed = new OwnerRoot(RootKind.StaticField, "Shop.Feed.Changed");
        var log = new OwnerRoot(RootKind.StaticField, "Shop.Log.Entries");
        var holder = new OwnerRoot(RootKind.StaticField, "Shop.Holder.Instance");
        OwnerChange[] owners =
        [
            Owner("h", null, holder, growing: true, ("Shop.Holder", null)),
            Owner("i", "h", holder, growing: true, ("Shop.Holder", null), ("Shop.Feed", "_feed")),
            Owner("j", "i", holder, growing: true, ("Shop.Holder", null), ("Shop.Feed", "_feed"), ("System.EventHandler", "Changed")),
            Owner("f", null, feed, growing: true, ("System.EventHandler", null)),
            Owner("l", null, log, growing: true, ("System.Collections.Generic.List<Shop.Entry>", null)),
        ];
        var diffs = new Dictionary<string, DiffReport>
        {
            [twoChains.Labels.Case] = WithOwners(Diff(Change(Widget, growing: true)), owners),
            [twoFields.Labels.Case] = WithOwners(Diff(Change(Widget, growing: true)), owners),
        };

        SeriesEvaluation series = Evaluate([twoChains, twoFields], diffs).Series!;

        Assert.Equal(1, Assert.Single(series.Results.Single(r => r.Case == twoChains.Labels.Case).Expected).OwnerRank);
        Assert.Equal(3, Assert.Single(series.Results.Single(r => r.Case == twoFields.Labels.Case).Expected).OwnerRank);
    }

    [Fact]
    public void A_labelled_field_that_no_growing_owner_holds_has_no_owner_rank()
    {
        using var corpus = new TempCorpus();
        SeriesCase leak = corpus.AddSeries(Series("event-growth.net11.0", [Expect("memory-leak", Subject.Type(Widget), Subject.Field("Shop.Feed.Changed"))]));
        DiffReport diff = WithOwners(Diff(Change(Widget, growing: true)), Owner("a", null, new OwnerRoot(RootKind.StaticField, "Shop.Feed.Changed"), growing: false, ("System.EventHandler", null)));

        SeriesEvaluation series = Evaluate([leak], new() { [leak.Labels.Case] = diff }).Series!;

        Assert.Null(Assert.Single(Assert.Single(series.Results).Expected).OwnerRank);
        Assert.Equal(0, series.LabelledOwnerFirst);
    }

    [Fact]
    public void A_trap_with_a_growing_owner_is_a_false_positive()
    {
        using var corpus = new TempCorpus();
        SeriesCase trap = corpus.AddSeries(Series("steady-state.net11.0", []));
        DiffReport diff = WithOwners(Diff(), Owner("a", null, new OwnerRoot(RootKind.Stack, null), growing: true, ("Shop.Request", null)));

        SeriesEvaluation series = Evaluate([trap], new() { [trap.Labels.Case] = diff }).Series!;

        Assert.Equal((1, 1), (series.TrapSeries, series.TrapsWithGrowth));
        Assert.Equal(["thread stacks > Shop.Request"], Assert.Single(series.Results).GrowingOwners);
    }

    [Fact]
    public void A_series_whose_diff_fails_fails_only_itself()
    {
        using var corpus = new TempCorpus();
        SeriesCase broken = corpus.AddSeries(Series("steady-state.net11.0", []));
        SeriesCase fine = corpus.AddSeries(Series("allocation-churn.net11.0", []));

        SeriesEvaluation series = Evaluator.Evaluate(
            [],
            (_, _) => throw new InvalidOperationException(),
            [broken, fine],
            (s, _) => s == broken ? throw new FileNotFoundException("The dump file does not exist.", "/corpus/steady-state/step2.dmp") : Diff(),
            Tool,
            TestContext.Current.CancellationToken).Series!;

        Assert.Equal((2, 1, 1, 1), (series.Cases, series.Compared, series.Failed, series.TrapSeries));
        SeriesResult failed = series.Results.Single(r => r.Case == broken.Labels.Case);
        Assert.Equal(AnalysisStatus.Failed, failed.Status);
        Assert.Contains("/corpus/steady-state/step2.dmp", failed.Error, StringComparison.Ordinal);
        Assert.Equal(AnalysisStatus.Complete, series.Results.Single(r => r.Case == fine.Labels.Case).Status);
    }

    [Fact]
    public void A_series_with_a_dump_that_could_not_be_compared_is_left_out_of_the_counts()
    {
        using var corpus = new TempCorpus();
        SeriesCase trap = corpus.AddSeries(Series("steady-state.net11.0", []));
        DiffReport partial = Diff() with
        {
            Status = DiffStatus.Partial,
            Verdict = new DiffVerdict { Kind = DiffVerdictKind.Inconclusive, Text = "verdict" },
        };

        SeriesEvaluation series = Evaluate([trap], new() { [trap.Labels.Case] = partial }).Series!;

        Assert.Equal((1, 0, 1, 0, 0), (series.Cases, series.Compared, series.Partial, series.Failed, series.TrapSeries));
        Assert.Equal(AnalysisStatus.Partial, Assert.Single(series.Results).Status);
    }

    [Fact]
    public void A_case_ID_in_two_series_folders_is_rejected()
    {
        using var corpus = new TempCorpus();
        corpus.WriteSeriesLabels("a", SeriesJson("steady-state.net11.0"));
        corpus.WriteSeriesLabels("b", SeriesJson("steady-state.net11.0"));

        var error = Assert.Throws<CorpusFormatException>(() => LabelledCorpus.ReadSeries(corpus.Root));
        Assert.Contains("steady-state.net11.0 appears in more than one series.json", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_corpus_without_series_has_no_series_section()
    {
        using var corpus = new TempCorpus();
        CorpusCase idle = corpus.Add(Labels("idle.net11.0", []));

        EvaluationReport report = Evaluator.Evaluate([idle], (_, _) => Report([], []), Tool, TestContext.Current.CancellationToken);

        Assert.Null(report.Series);
    }

    [Fact]
    public void Markdown_lists_each_series_with_its_verdict_and_rank()
    {
        using var corpus = new TempCorpus();
        SeriesCase leak = corpus.AddSeries(Series("event-growth.net11.0", [Expect("memory-leak", Subject.Type(Widget))]));
        EvaluationReport report = Evaluate([leak], new() { [leak.Labels.Case] = Diff(Change(Widget, growing: true)) });
        using var writer = new StringWriter();

        MarkdownReport.Write(report, writer);

        string text = writer.ToString();
        Assert.Contains("## Dump diff on series", text, StringComparison.Ordinal);
        Assert.Contains("| event-growth.net11.0 | memory-leak | growth | Shop.Widget | 1 | none | - |", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_escapes_type_names_from_the_dump()
    {
        using var corpus = new TempCorpus();
        SeriesCase leak = corpus.AddSeries(Series("event-growth.net11.0", [Expect("memory-leak", Subject.Type(Widget))]));
        EvaluationReport report = Evaluate([leak], new() { [leak.Labels.Case] = Diff(Change("Shop.Cache<Shop.Entry>", growing: true)) });
        using var writer = new StringWriter();

        MarkdownReport.Write(report, writer);

        Assert.Contains(@"Shop.Cache\<Shop.Entry\>", writer.ToString(), StringComparison.Ordinal);
    }

    private static EvaluationReport Evaluate(IReadOnlyList<SeriesCase> series, Dictionary<string, DiffReport> diffs) =>
        Evaluator.Evaluate([], (_, _) => throw new InvalidOperationException(), series, (s, _) => diffs[s.Labels.Case], Tool, TestContext.Current.CancellationToken);

    private static string SeriesJson(string caseId) =>
        $$$"""{"schemaVersion":1,"case":"{{{caseId}}}","series":{"name":"x","problem":"none"},"steps":[{"file":"step1.dmp"},{"file":"step2.dmp"}],"afterFix":null,"grown":[],"dump":{"os":"linux"},"runtime":{"targetFramework":"net11.0","version":null}}""";

    private static SeriesLabels Series(string caseId, IReadOnlyList<LabelledFinding> grown, bool afterFix = false) => new(
        LabelledCorpus.SeriesSchemaVersion,
        caseId,
        new ScenarioLabel(caseId.Split('.')[0], grown.Count == 0 ? "none" : grown[0].Problem),
        [new StepLabel("step1.dmp"), new StepLabel("step2.dmp"), new StepLabel("step3.dmp")],
        afterFix ? new StepLabel("after-fix.dmp") : null,
        grown,
        new SeriesDumpLabel("linux"),
        new RuntimeLabel("net11.0", null));

    private static TypeChange Change(string type, bool growing) => new()
    {
        Type = type,
        Counts = [1, 2, 3],
        Bytes = [10, 20, 30],
        CountDelta = 2,
        BytesDelta = 20,
        BytesTrend = Trend.Grew,
        CountTrend = Trend.Grew,
        Growing = growing,
    };

    private static DiffReport Diff(params TypeChange[] changes) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = Tool,
        Status = DiffStatus.Complete,
        Verdict = new DiffVerdict { Kind = changes.Any(c => c.Growing) ? DiffVerdictKind.Growth : DiffVerdictKind.NoGrowth, Text = "verdict" },
        SameProcess = true,
        Thresholds = new DiffThresholds { MinBytes = 1, MinCount = 1 },
        Dumps = [],
        Types = new TypeChanges { Total = changes.Length, Skip = 0, Truncated = false, Items = changes },
        Owners = null,
        Timing = new DiffTiming { TotalMs = 1, DumpMs = [] },
    };

    private static DiffReport WithOwners(DiffReport report, params OwnerChange[] owners) =>
        report with { Owners = new OwnerChanges { SignatureVersion = "dumpminer-owner-1", Total = owners.Length, Skip = 0, Truncated = false, Items = owners } };

    // An owner whose chain is the root, then each (type, field) step.
    private static OwnerChange Owner(string signature, string? parent, OwnerRoot root, bool growing, params (string Type, string? Field)[] steps) => new()
    {
        Signature = signature,
        Parent = parent,
        Root = root,
        Steps = [.. steps.Select(s => new OwnerStep(s.Type, s.Field))],
        Counts = [1, 2, 3],
        Bytes = [10, 20, 30],
        CountDelta = 2,
        BytesDelta = 20,
        BytesTrend = Trend.Grew,
        CountTrend = Trend.Grew,
        Growing = growing,
    };
}
