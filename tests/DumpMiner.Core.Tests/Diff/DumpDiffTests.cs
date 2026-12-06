// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Tests.Diff;

public sealed class DumpDiffTests
{
    private const string Widget = "App.Widget";
    private const string Bytes = "System.Byte[]";
    private const long MiB = 1024 * 1024;

    [Theory]
    [InlineData(new long[] { 1, 2, 3 }, Trend.Grew)]
    [InlineData(new long[] { 3, 2, 1 }, Trend.Shrank)]
    [InlineData(new long[] { 2, 2, 2 }, Trend.Unchanged)]
    [InlineData(new long[] { 1, 3, 3 }, Trend.Mixed)]
    [InlineData(new long[] { 1, 3, 2 }, Trend.Mixed)]
    [InlineData(new long[] { 3, 2, 2 }, Trend.Mixed)]
    [InlineData(new long[] { 1, 2 }, Trend.Grew)]
    public void Trend_follows_every_interval(long[] values, Trend expected) =>
        Assert.Equal(expected, DumpDiff.TrendOf(values));

    [Fact]
    public void A_type_whose_bytes_rise_in_every_interval_by_the_threshold_grows()
    {
        DiffReport report = Build(
            Census(1, (Bytes, 10, 1 * MiB)),
            Census(1, (Bytes, 20, 2 * MiB)),
            Census(1, (Bytes, 30, 3 * MiB)));

        TypeChange change = Assert.Single(report.Types.Items);
        Assert.True(change.Growing);
        Assert.Equal(Trend.Grew, change.BytesTrend);
        Assert.Equal(2 * MiB, change.BytesDelta);
        Assert.Equal(20, change.CountDelta);
        Assert.Equal([10L, 20L, 30L], change.Counts);
        Assert.Equal(DiffVerdictKind.Growth, report.Verdict.Kind);
        Assert.Equal(DiffStatus.Complete, report.Status);
        Assert.True(report.SameProcess);
    }

    [Fact]
    public void A_type_whose_count_rises_by_the_threshold_grows_even_when_its_bytes_are_small()
    {
        DiffReport report = Build(
            Census(1, (Widget, 2000, 64_000)),
            Census(1, (Widget, 4000, 128_000)),
            Census(1, (Widget, 6000, 192_000)));

        Assert.True(Assert.Single(report.Types.Items).Growing);
    }

    [Fact]
    public void Warm_up_that_stops_is_not_growth()
    {
        DiffReport report = Build(
            Census(1, (Bytes, 20, 5 * MiB)),
            Census(1, (Bytes, 40, 10 * MiB)),
            Census(1, (Bytes, 40, 10 * MiB)));

        TypeChange change = Assert.Single(report.Types.Items);
        Assert.False(change.Growing);
        Assert.Equal(Trend.Mixed, change.BytesTrend);
        Assert.Equal(DiffVerdictKind.NoGrowth, report.Verdict.Kind);
    }

    [Fact]
    public void Warm_up_is_not_growth_even_when_other_objects_of_its_type_come_and_go()
    {
        DiffReport report = Build(
            Census(1, (Bytes, 20, 5 * MiB)),
            Census(1, (Bytes, 40, 10 * MiB)),
            Census(1, (Bytes, 41, (10 * MiB) + (16 * 1024))));

        TypeChange change = Assert.Single(report.Types.Items);
        Assert.Equal(Trend.Grew, change.BytesTrend);
        Assert.False(change.Growing);
    }

    [Fact]
    public void Steady_growth_by_the_share_of_the_thresholds_grows_and_just_below_does_not()
    {
        DiffReport atShare = Build(
            Census(1, (Bytes, 0, 0), (Widget, 0, 0)),
            Census(1, (Bytes, 1, 512 * 1024), (Widget, 500, 1)),
            Census(1, (Bytes, 2, MiB), (Widget, 1000, 2)));
        DiffReport belowShare = Build(
            Census(1, (Bytes, 0, 0), (Widget, 0, 0)),
            Census(1, (Bytes, 1, (512 * 1024) - 1), (Widget, 499, 1)),
            Census(1, (Bytes, 2, MiB - 2), (Widget, 998, 2)));

        Assert.All(atShare.Types.Items, t => Assert.True(t.Growing, t.Type));
        Assert.All(belowShare.Types.Items, t => Assert.False(t.Growing, t.Type));
        Assert.Equal(DiffVerdictKind.NoGrowth, belowShare.Verdict.Kind);
    }

    [Fact]
    public void A_zero_threshold_still_needs_a_rise_in_every_interval()
    {
        DiffReport report = Build(
            new DiffOptions { MinBytes = 0, MinCount = 0 },
            Census(1, (Widget, 1, 10)),
            Census(1, (Widget, 1, 10), ("Other", 1, 10)),
            Census(1, (Widget, 2, 20)));

        Assert.All(report.Types.Items, t => Assert.False(t.Growing, t.Type));
    }

    [Fact]
    public void The_verdict_names_the_type_that_gained_the_most_bytes_and_only_what_rose()
    {
        DiffReport report = Build(
            Census(1, ("Shrinking", 1000, 60 * MiB), (Widget, 0, 0)),
            Census(1, ("Shrinking", 2000, 30 * MiB), (Widget, 1, 6 * MiB)),
            Census(1, ("Shrinking", 3000, 10 * MiB), (Widget, 2, 12 * MiB)));

        Assert.Equal([Widget, "Shrinking"], report.Types.Items.Select(t => t.Type));
        Assert.All(report.Types.Items, t => Assert.True(t.Growing, t.Type));
        Assert.Contains("the most, App.Widget, by 12.0 MiB and 2 objects.", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_type_that_grew_only_in_count_is_cited_by_count()
    {
        DiffReport report = Build(
            Census(1, (Widget, 1000, 3 * MiB)),
            Census(1, (Widget, 2000, 2 * MiB)),
            Census(1, (Widget, 3000, 1 * MiB)));

        Assert.Contains("the most, App.Widget, by 2,000 objects.", report.Verdict.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("-", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 0, -1)]
    public void Negative_options_are_rejected(long minBytes, long minCount, int top) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DumpDiff.Compare(["a.dmp", "b.dmp"], new DiffOptions { MinBytes = minBytes, MinCount = minCount, Top = top }, cancellationToken: TestContext.Current.CancellationToken));

    [Theory]
    [InlineData(-1, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 0, -1)]
    public void Negative_options_are_rejected_for_censuses_too(long minBytes, long minCount, int top) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DumpDiff.Compare([Census(1), Census(1)], new DiffOptions { MinBytes = minBytes, MinCount = minCount, Top = top }, Stopwatch.GetTimestamp()));

    [Fact]
    public void Comparing_censuses_needs_two_of_them_and_no_null()
    {
        Assert.Throws<ArgumentException>(() => DumpDiff.Compare([Census(1)], null, Stopwatch.GetTimestamp()));
        Assert.Throws<ArgumentException>(() => DumpDiff.Compare([Census(1), null!], null, Stopwatch.GetTimestamp()));
    }

    [Fact]
    public void A_census_read_back_from_its_json_compares_the_same()
    {
        HeapCensus[] censuses =
        [
            Census(7, (Widget, 1000, 32_000), (Bytes, 1, 10)) with { Note = "1 thread stack is not in the dump." },
            NotCompared(null),
            Census(7, (Widget, 3000, 96_000)),
        ];
        HeapCensus[] read = [.. censuses.Select(c => JsonSerializer.Deserialize(JsonSerializer.Serialize(c, CensusJsonContext.Default.HeapCensus), CensusJsonContext.Default.HeapCensus)!)];

        Assert.Equal(Json(Build(censuses)), Json(Build(read)));
        Assert.Equal(censuses[0].Heap!.Types, read[0].Heap!.Types);
    }

    [Fact]
    public void Stacks_missing_from_a_dump_are_counted_and_noted()
    {
        DiffReport report = Build(Census(1, (Widget, 1, 10)), Census(1, (Widget, 2, 20)) with { Heap = Live((Widget, 2, 20)) with { UnscannedStacks = 2 }, Note = "2 thread stacks are not in the dump." });

        Assert.Equal(0, report.Dumps[0].UnscannedStacks);
        Assert.Equal(2, report.Dumps[1].UnscannedStacks);
        Assert.Equal(DiffStatus.Complete, report.Status);
        Assert.NotNull(report.Dumps[1].Note);
    }

    [Fact]
    public void With_two_dumps_the_verdict_says_growth_cannot_be_told_from_warm_up()
    {
        DiffReport report = Build(Census(1, (Bytes, 20, 5 * MiB)), Census(1, (Bytes, 40, 10 * MiB)));

        Assert.Equal(DiffVerdictKind.Growth, report.Verdict.Kind);
        Assert.Contains("Two dumps cannot tell growth from warm-up", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Types_that_did_not_change_are_not_listed()
    {
        DiffReport report = Build(
            Census(1, (Widget, 5, 500), (Bytes, 1, 100)),
            Census(1, (Widget, 5, 500), (Bytes, 2, 200)));

        Assert.Equal(Bytes, Assert.Single(report.Types.Items).Type);
        Assert.Equal(1, report.Types.Total);
    }

    [Fact]
    public void A_type_missing_from_a_dump_counts_as_none()
    {
        DiffReport report = Build(Census(1), Census(1, (Widget, 3000, 96_000)));

        TypeChange change = Assert.Single(report.Types.Items);
        Assert.Equal([0L, 3000L], change.Counts);
        Assert.True(change.Growing);
    }

    [Fact]
    public void Growing_types_come_first_then_the_largest_changes()
    {
        DiffReport report = Build(
            Census(1, ("Shrinking", 100, 50 * MiB), (Widget, 1000, 32_000), ("Small", 1, 10)),
            Census(1, ("Shrinking", 10, 5 * MiB), (Widget, 3000, 96_000), ("Small", 2, 20)));

        Assert.Equal([Widget, "Shrinking", "Small"], report.Types.Items.Select(t => t.Type));
    }

    [Fact]
    public void Top_cuts_the_list_and_says_so()
    {
        DiffReport report = Build(
            new DiffOptions { Top = 1 },
            Census(1, ("A", 1, 10), ("B", 1, 10)),
            Census(1, ("A", 2, 30), ("B", 2, 20)));

        Assert.Equal("A", Assert.Single(report.Types.Items).Type);
        Assert.Equal(2, report.Types.Total);
        Assert.True(report.Types.Truncated);
    }

    [Fact]
    public void A_dump_that_could_not_be_compared_makes_the_report_partial_and_no_growth_inconclusive()
    {
        DiffReport report = Build(
            Census(1, (Widget, 1, 10)),
            NotCompared(1),
            Census(1, (Widget, 1, 10)));

        Assert.Equal(DiffStatus.Partial, report.Status);
        Assert.Equal(DiffVerdictKind.Inconclusive, report.Verdict.Kind);
        Assert.Contains("1 of the 3 could not be compared", report.Verdict.Text, StringComparison.Ordinal);
        Assert.False(report.Dumps[1].Compared);
        Assert.Equal(NotComparedReason.HeapNotInDump, report.Dumps[1].ReasonCode);
    }

    [Fact]
    public void Growth_among_the_compared_dumps_is_reported_with_nulls_for_the_others()
    {
        DiffReport report = Build(
            Census(1, (Widget, 1000, 32_000)),
            NotCompared(1),
            Census(1, (Widget, 3000, 96_000)));

        Assert.Equal(DiffVerdictKind.Growth, report.Verdict.Kind);
        Assert.Equal(DiffStatus.Partial, report.Status);
        Assert.Equal([1000L, null, 3000L], Assert.Single(report.Types.Items).Counts);
    }

    [Fact]
    public void Fewer_than_two_compared_dumps_compare_nothing()
    {
        DiffReport report = Build(Census(1, (Widget, 1, 10)), NotCompared(1));

        Assert.Equal(DiffVerdictKind.Inconclusive, report.Verdict.Kind);
        Assert.Empty(report.Types.Items);
    }

    [Fact]
    public void Dumps_of_different_processes_are_flagged()
    {
        DiffReport report = Build(Census(1, (Widget, 1, 10)), Census(2, (Widget, 1, 10)));

        Assert.False(report.SameProcess);
        Assert.Contains("different processes", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dump_without_a_process_ID_leaves_it_unknown()
    {
        DiffReport report = Build(Census(1), Census(null));

        Assert.Null(report.SameProcess);
    }

    [Fact]
    public void The_report_serializes_with_every_property_and_kebab_case_values()
    {
        DiffReport report = Build(Census(1, (Widget, 1000, 32_000)), NotCompared(1), Census(1, (Widget, 3000, 96_000)));

        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(report, AnalysisJsonContext.Default.DiffReport));

        JsonElement root = json.RootElement;
        Assert.Equal(AnalysisReport.CurrentSchemaVersion, root.GetProperty("schemaVersion").GetString());
        Assert.Equal("growth", root.GetProperty("verdict").GetProperty("kind").GetString());
        Assert.Equal("heap-not-in-dump", root.GetProperty("dumps")[1].GetProperty("reasonCode").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("dumps")[1].GetProperty("liveBytes").ValueKind);
        JsonElement change = root.GetProperty("types").GetProperty("items")[0];
        Assert.Equal("grew", change.GetProperty("countTrend").GetString());
        Assert.Equal(JsonValueKind.Null, change.GetProperty("counts")[1].ValueKind);
    }

    [Fact]
    public void A_reason_a_dump_was_not_compared_is_spelled_as_the_same_reason_for_a_rule()
    {
        Assert.Equal(AnalysisJsonContext.Wire(OutcomeReason.NoRuntime), AnalysisJsonContext.Wire(NotComparedReason.NoRuntime));
        Assert.Equal(AnalysisJsonContext.Wire(OutcomeReason.HeapNotInDump), AnalysisJsonContext.Wire(NotComparedReason.HeapNotInDump));
    }

    [Fact]
    public void Markdown_shows_the_verdict_the_dumps_and_each_change()
    {
        DiffReport report = Build(Census(1, (Widget, 1000, 32_000)), NotCompared(1), Census(1, (Widget, 3000, 96_000)));
        using var writer = new StringWriter();

        MarkdownDiffWriter.Write(report, writer);

        string text = writer.ToString();
        Assert.Contains(report.Verdict.Text, text, StringComparison.Ordinal);
        Assert.Contains("| App.Widget | yes | 1,000 → - → 3,000 |", text, StringComparison.Ordinal);
        Assert.Contains("b.dmp: It was not compared", text, StringComparison.Ordinal);
    }

    // CI validates this file against the published schema; locally the test only writes it.
    [Fact]
    public void Sample_output_is_written_for_schema_validation()
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_SAMPLE_OUTPUT");
        Assert.SkipWhen(root is null, "Set DUMPMINER_SAMPLE_OUTPUT to a directory to write the sample outputs.");

        string directory = Directory.CreateDirectory(Path.Combine(root, "diff")).FullName;
        DiffReport report = Build(Census(1, (Widget, 1000, 32_000), (Bytes, 1, 10)), NotCompared(1), Census(1, (Widget, 3000, 96_000)));
        File.WriteAllText(Path.Combine(directory, "sample.json"), JsonSerializer.Serialize(report, AnalysisJsonContext.Default.DiffReport));
    }

    private static DiffReport Build(params HeapCensus[] censuses) => Build(new DiffOptions(), censuses);

    private static string Json(DiffReport report) =>
        JsonSerializer.Serialize(report with { Timing = new DiffTiming { TotalMs = 0, DumpMs = [] } }, AnalysisJsonContext.Default.DiffReport);

    private static DiffReport Build(DiffOptions options, params HeapCensus[] censuses)
    {
        // Name the dumps a.dmp, b.dmp, ... in order.
        HeapCensus[] named = [.. censuses.Select((c, i) => c with { Dump = c.Dump with { Path = $"/dumps/{(char)('a' + i)}.dmp" } })];
        return DumpDiff.Compare(named, options, Stopwatch.GetTimestamp());
    }

    private static HeapCensus Census(int? processId, params (string Type, long Count, long Bytes)[] types) =>
        new(Summary(), processId, Live(types), null, null, 1);

    private static LiveHeap Live(params (string Type, long Count, long Bytes)[] types) => new(
        types.ToDictionary(t => t.Type, t => new TypeTotal(t.Count, t.Bytes), StringComparer.Ordinal),
        types.Sum(t => t.Count),
        types.Sum(t => t.Bytes),
        0);

    private static HeapCensus NotCompared(int? processId) =>
        new(Summary(), processId, null, NotComparedReason.HeapNotInDump, "It was not compared because the dump does not hold the whole managed heap.", 1);

    private static DumpSummary Summary() => new("/dumps/x.dmp", DumpOS.Linux, "X64", []);
}
