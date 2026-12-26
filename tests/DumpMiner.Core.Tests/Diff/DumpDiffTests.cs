// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Engine;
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
    public void A_dump_is_left_out_before_its_heap_is_walked_when_no_runtime_opened_or_a_walk_can_miss_objects()
    {
        static RuntimeSummary Runtime(double? coverage, bool? walkable, string? error = null) =>
            new(RuntimeKind.Core, "11.0.0", null, "libcoreclr.so", null, [], 3, 1 << 20, coverage, walkable, false, error, error is null ? null : RuntimeOpenError.DacNotFound);
        static CompareShortfall? Of(params RuntimeSummary[] runtimes) => HeapCensus.Shortfall(Summary() with { Runtimes = runtimes });

        Assert.Null(Of(Runtime(1, true)));
        // As the census, the first runtime that opened counts.
        Assert.Null(Of(Runtime(null, null, "No DAC was found."), Runtime(1, true)));
        Assert.Equal(
            new CompareShortfall(
                NotComparedReason.HeapNotInDump,
                "the dump does not hold the whole managed heap, so a heap walk can miss objects",
                $"To compare it, {HeapState.FullDumpInstruction}."),
            Of(Runtime(0.04, false)));
        Assert.Equal(
            new CompareShortfall(NotComparedReason.HeapNotInDump, "the dump was written during a garbage collection, so a heap walk can miss objects", "To compare it, capture the dump again."),
            Of(Runtime(1, false)));
        Assert.Equal(new CompareShortfall(NotComparedReason.NoRuntime, "no .NET runtime in it could be opened", null), Of(Runtime(null, null, "No DAC was found.")));
        Assert.Equal(new CompareShortfall(NotComparedReason.NoRuntime, "it holds no .NET runtime", null), Of());
    }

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
        // The same sentence with exact sizes, for a viewer that shows them as SOS prints them.
        Assert.Equal(report.Verdict.Text.Replace("12.0 MiB", "12,582,912 bytes", StringComparison.Ordinal), report.Verdict.ExactText);
    }

    [Fact]
    public void A_verdict_without_a_size_has_no_exact_text()
    {
        DiffReport report = Build(
            Census(1, (Widget, 1000, 3 * MiB)),
            Census(1, (Widget, 2000, 2 * MiB)),
            Census(1, (Widget, 3000, 1 * MiB)));

        Assert.Contains("the most, App.Widget, by 2,000 objects.", report.Verdict.Text, StringComparison.Ordinal);
        Assert.Null(report.Verdict.ExactText);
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
    public void A_negative_skip_is_rejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => DumpDiff.Compare([Census(1), Census(1)], new DiffOptions { Skip = -1 }, Stopwatch.GetTimestamp()));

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
            Owned(Census(7, (Widget, 1000, 32_000), (Bytes, 1, 10)) with { Note = "1 thread stack is not in the dump." }, Top(1, MiB), Child(1, 900_000)),
            NotCompared(null),
            Owned(Census(7, (Widget, 3000, 96_000)), Top(3, 3 * MiB), Child(3, 2_900_000)),
        ];
        HeapCensus[] read = [.. censuses.Select(c => JsonSerializer.Deserialize(JsonSerializer.Serialize(c, EngineJsonContext.Default.HeapCensus), EngineJsonContext.Default.HeapCensus)!)];

        Assert.Equal(Json(Build(censuses)), Json(Build(read)));
        Assert.Equal(censuses[0].Heap!.Types, read[0].Heap!.Types);
        Assert.Equal(censuses[0].Heap!.Owners!.Items, read[0].Heap!.Owners!.Items);
        Assert.NotEmpty(Build(read).Owners!.Items);
    }

    [Fact]
    public void An_owner_that_keeps_more_alive_in_every_interval_grows_and_its_chain_comes_from_its_parents()
    {
        DiffReport report = Build(
            Owned(Census(1), Top(10, 1 * MiB), Child(9, 900_000)),
            Owned(Census(1), Top(20, 2 * MiB), Child(19, 1_900_000)),
            Owned(Census(1), Top(30, 3 * MiB), Child(29, 2_900_000)));

        Assert.Equal([TopOwner, ChildOwner], report.Owners!.Items.Select(o => o.Signature));
        OwnerChange top = report.Owners.Items[0];
        OwnerChange child = report.Owners.Items[1];
        Assert.All(report.Owners.Items, o => Assert.True(o.Growing, o.Signature));
        Assert.Null(top.Parent);
        Assert.Equal(TopOwner, child.Parent);
        Assert.Equal(new OwnerRoot(RootKind.StaticField, CacheField), child.Root);
        Assert.Equal([new OwnerStep(CacheType, null), new OwnerStep(Widget, "_items")], child.Steps);
        Assert.Equal([1 * MiB, 2 * MiB, 3 * MiB], top.Bytes);
        Assert.Equal([10L, 20L, 30L], top.Counts);
        Assert.Equal(2 * MiB, top.BytesDelta);
        Assert.Equal(Trend.Grew, top.BytesTrend);
        Assert.Equal(OwnerSignatureVersion, report.Owners.SignatureVersion);
        Assert.Equal(DiffVerdictKind.Growth, report.Verdict.Kind);
    }

    [Fact]
    public void Owners_that_gained_the_same_come_top_most_first()
    {
        DiffReport report = Build(
            Owned(Census(1), Child(10, 1 * MiB), Top(10, 1 * MiB)),
            Owned(Census(1), Child(20, 2 * MiB), Top(20, 2 * MiB)),
            Owned(Census(1), Child(30, 3 * MiB), Top(30, 3 * MiB)));

        Assert.Equal([TopOwner, ChildOwner], report.Owners!.Items.Select(o => o.Signature));
    }

    [Fact]
    public void An_owner_missing_from_a_dump_keeps_nothing_alive_there()
    {
        DiffReport report = Build(Owned(Census(1)), Owned(Census(1), Top(3000, 2 * MiB)));

        OwnerChange change = Assert.Single(report.Owners!.Items);
        Assert.Equal([0L, 2 * MiB], change.Bytes);
        Assert.True(change.Growing);
    }

    [Fact]
    public void Owners_that_did_not_change_are_not_listed()
    {
        DiffReport report = Build(
            Owned(Census(1), Top(10, MiB), Child(9, 900_000)),
            Owned(Census(1), Top(11, MiB + 100), Child(9, 900_000)));

        Assert.Equal(TopOwner, Assert.Single(report.Owners!.Items).Signature);
        Assert.Equal(1, report.Owners.Total);
    }

    [Fact]
    public void A_census_whose_owners_do_not_form_a_tree_is_rejected()
    {
        HeapCensus orphan = Owned(Census(1), (ChildOwner, Child(1, 10).Owner with { Parent = "0000000000000000" }));
        HeapCensus loop = Owned(Census(1), (TopOwner, Top(1, 10).Owner with { Parent = ChildOwner }), Child(1, 10));

        Assert.Contains("is missing", Assert.Throws<ArgumentException>(() => DumpDiff.Compare([Owned(Census(1)), orphan], null, Stopwatch.GetTimestamp())).Message, StringComparison.Ordinal);
        Assert.Contains("loops", Assert.Throws<ArgumentException>(() => DumpDiff.Compare([Owned(Census(1)), loop], null, Stopwatch.GetTimestamp())).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_verdict_counts_a_growing_owner_and_those_above_it_as_one_chain()
    {
        DiffReport report = Build(
            Owned(Census(1), Top(10, 1 * MiB), Child(9, 900_000)),
            Owned(Census(1), Top(20, 2 * MiB), Child(19, 1_900_000)),
            Owned(Census(1), Top(30, 3 * MiB), Child(29, 2_900_000)));

        Assert.Equal(2, report.Owners!.Items.Count(o => o.Growing));
        Assert.Equal("No type grew, but the static field App.Cache.Items kept more and more objects alive over the 3 dumps compared: 2.0 MiB and 20 objects more. The chain, each holding the next: App.Cache > App.Widget.", report.Verdict.Text);
    }

    [Fact]
    public void Top_cuts_the_owners_too_and_the_verdict_still_names_the_chain()
    {
        DiffReport report = Build(
            new DiffOptions { Top = 1 },
            Owned(Census(1), Top(10, 1 * MiB), Child(9, 900_000)),
            Owned(Census(1), Top(20, 2 * MiB), Child(19, 1_900_000)));

        Assert.Equal(TopOwner, Assert.Single(report.Owners!.Items).Signature);
        Assert.Equal(2, report.Owners.Total);
        Assert.True(report.Owners.Truncated);
        Assert.EndsWith("the static field App.Cache.Items kept more and more objects alive over the 2 dumps compared: 1.0 MiB and 10 objects more. The chain, each holding the next: App.Cache. Two dumps cannot tell growth from warm-up; compare a third dump taken later.", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Skip_pages_the_types_and_the_owners_and_an_owner_names_its_parent_on_another_page()
    {
        HeapCensus[] censuses =
        [
            Owned(Census(1, (Widget, 1000, 1 * MiB), (Bytes, 1000, 1 * MiB), (CacheType, 1, 10)), Top(2001, 2 * MiB), Child(2000, 2 * MiB), (BytesOwner, Leaf(1000, 1 * MiB))),
            Owned(Census(1, (Widget, 2000, 2 * MiB), (Bytes, 2000, 2 * MiB), (CacheType, 1, 20)), Top(4001, 4 * MiB), Child(4000, 4 * MiB), (BytesOwner, Leaf(2000, 2 * MiB))),
            Owned(Census(1, (Widget, 3000, 3 * MiB), (Bytes, 3000, 3 * MiB), (CacheType, 1, 30)), Top(6001, 6 * MiB), Child(6000, 6 * MiB), (BytesOwner, Leaf(3000, 3 * MiB))),
        ];
        DiffReport all = Build(new DiffOptions { Top = 0 }, censuses);

        DiffReport first = Build(new DiffOptions { Top = 2 }, censuses);
        DiffReport rest = Build(new DiffOptions { Skip = 2, Top = 2 }, censuses);
        DiffReport past = Build(new DiffOptions { Skip = 5, Top = 2 }, censuses);

        Assert.Equal((3, 3), (all.Types.Total, all.Owners!.Total));
        Assert.Equal([TopOwner, ChildOwner, BytesOwner], all.Owners.Items.Select(o => o.Signature));
        Assert.All([first, rest, past], page => Assert.Equal((all.Verdict, 3, 3), (page.Verdict, page.Types.Total, page.Owners!.Total)));
        Assert.Equal((0, 2, 3), (first.Types.Skip, rest.Types.Skip, past.Types.Skip));
        Assert.Equal((0, 2, 3), (first.Owners!.Skip, rest.Owners!.Skip, past.Owners!.Skip));
        Assert.Equal((true, false, false), (first.Types.Truncated, rest.Types.Truncated, past.Types.Truncated));
        Assert.Equal((true, false, false), (first.Owners.Truncated, rest.Owners.Truncated, past.Owners.Truncated));
        Assert.Equal(all.Types.Items.Select(t => t.Type), [.. first.Types.Items.Select(t => t.Type), .. rest.Types.Items.Select(t => t.Type)]);
        Assert.Empty(past.Types.Items);
        Assert.Empty(past.Owners.Items);

        // The byte arrays' owner is alone on the second page, and names its parent, which is on the first, by signature.
        OwnerChange bytes = Assert.Single(rest.Owners.Items);
        Assert.Equal((BytesOwner, ChildOwner), (bytes.Signature, bytes.Parent));
        Assert.Equal(ChildOwner, first.Owners.Items[1].Signature);

        // The later page says where it starts, and an owner whose parent is not on it shows its whole chain.
        using var writer = new StringWriter();
        MarkdownDiffWriter.Write(rest, writer);
        string text = writer.ToString().ReplaceLineEndings("\n");
        Assert.Contains("## Types that changed (3 to 3 of 3)\n", text, StringComparison.Ordinal);
        Assert.Contains("## Owners that changed (3 to 3 of 3)\n", text, StringComparison.Ordinal);
        Assert.Contains("\n- **growing** 1.0 MiB → 2.0 MiB → 3.0 MiB (2.0 MiB, 2,000 objects): static field App.Cache.Items > App.Cache > ", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_owners_the_report_has_none_and_the_verdict_speaks_of_types()
    {
        DiffReport report = Build(Census(1, (Widget, 1, 10)), Census(1, (Widget, 1, 10)));

        Assert.Null(report.Owners);
        Assert.StartsWith("No type grew in every interval", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void With_owners_a_verdict_of_no_growth_speaks_of_types_and_owners()
    {
        DiffReport report = Build(Owned(Census(1, (Widget, 1, 10)), Top(1, 10)), Owned(Census(1, (Widget, 1, 10)), Top(1, 10)));

        Assert.Empty(report.Owners!.Items);
        Assert.StartsWith("No type or owner grew in every interval", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_verdict_names_the_owner_that_gained_the_most_before_the_types()
    {
        DiffReport report = Build(
            Owned(Census(1, (Widget, 1000, 1 * MiB)), Top(1001, 1 * MiB)),
            Owned(Census(1, (Widget, 2000, 2 * MiB)), Top(2001, 2 * MiB)),
            Owned(Census(1, (Widget, 3000, 3 * MiB)), Top(3001, 3 * MiB)));

        Assert.Equal(
            "The static field App.Cache.Items kept more and more objects alive over the 3 dumps compared: 2.0 MiB and 2,000 objects more, all of the live heap's growth. 1 type grew; the most, App.Widget, by 2.0 MiB and 2,000 objects. The chain, each holding the next: App.Cache.",
            report.Verdict.Text);
    }

    [Theory]
    [InlineData(987, "98% of the live heap's growth")]
    [InlineData(996, "all of the live heap's growth")]
    [InlineData(1100, "more than the whole live heap grew, as other objects were freed")]
    public void The_verdict_rounds_the_owner_s_share_of_the_growth_down(long thousandths, string share)
    {
        const long Grew = 2 * MiB;
        DiffReport report = Build(
            Owned(Census(1, (Widget, 1000, 1 * MiB)), Top(1001, 1 * MiB)),
            Owned(Census(1, (Widget, 2000, 2 * MiB)), Top(2001, 2 * MiB)),
            Owned(Census(1, (Widget, 3000, 1 * MiB + Grew)), Top(3001, 1 * MiB + (Grew * thousandths / 1000))));

        Assert.Contains($" and 2,000 objects more, {share}.", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_verdict_says_which_types_that_grew_are_steps_of_the_chain()
    {
        DiffReport report = Build(
            Owned(Census(1, (Widget, 1000, 1 * MiB), (Bytes, 1000, 1 * MiB)), Top(2001, 2 * MiB), Child(2000, 2 * MiB)),
            Owned(Census(1, (Widget, 2000, 2 * MiB), (Bytes, 2000, 2 * MiB)), Top(4001, 4 * MiB), Child(4000, 4 * MiB)),
            Owned(Census(1, (Widget, 3000, 3 * MiB), (Bytes, 3000, 3 * MiB)), Top(6001, 6 * MiB), Child(6000, 6 * MiB)));

        Assert.Equal(
            "The static field App.Cache.Items kept more and more objects alive over the 3 dumps compared: 4.0 MiB and 4,000 objects more, all of the live heap's growth. 2 types grew, 1 of them on its chain; the most, App.Widget, by 2.0 MiB and 2,000 objects. The chain, each holding the next: App.Cache > App.Widget.",
            report.Verdict.Text);

        // All the types that grew on the chain: named in its order, each with its gain.
        DiffReport held = Build(
            Owned(Census(1, (Widget, 1000, 1 * MiB), (CacheType, 1, 1 * MiB)), Top(1001, 2 * MiB), Child(1000, 1 * MiB)),
            Owned(Census(1, (Widget, 2000, 2 * MiB), (CacheType, 1, 2 * MiB)), Top(2001, 4 * MiB), Child(2000, 2 * MiB)),
            Owned(Census(1, (Widget, 3000, 3 * MiB), (CacheType, 1, 3 * MiB)), Top(3001, 6 * MiB), Child(3000, 3 * MiB)));
        Assert.Contains(
            "2 types grew, all of them on its chain of references: App.Cache (+2.0 MiB) and App.Widget (+2,000 objects, +2.0 MiB). The chain, each holding the next: App.Cache > App.Widget.",
            held.Verdict.Text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_verdict_says_what_share_of_the_heap_growth_the_chain_is_and_which_objects_it_gained()
    {
        // The chain gained the 2,000 widgets and their 2,000 byte arrays, half of what the live heap gained.
        DiffReport all = Build(
            Owned(Census(1, (Widget, 1000, 1 * MiB), (Bytes, 1000, 1 * MiB), ("App.Other", 10, 1 * MiB)), Top(2001, 2 * MiB), Child(2000, 2 * MiB)),
            Owned(Census(1, (Widget, 2000, 2 * MiB), (Bytes, 2000, 2 * MiB), ("App.Other", 10, 3 * MiB)), Top(4001, 4 * MiB), Child(4000, 4 * MiB)),
            Owned(Census(1, (Widget, 3000, 3 * MiB), (Bytes, 3000, 3 * MiB), ("App.Other", 10, 5 * MiB)), Top(6001, 6 * MiB), Child(6000, 6 * MiB)));
        string text = all.Verdict.Text;
        Assert.StartsWith("The static field App.Cache.Items kept more and more objects alive over the 3 dumps compared: 4.0 MiB and 4,000 objects more, 50% of the live heap's growth.", text, StringComparison.Ordinal);

        // Only when the types that grew are all on the chain and their objects add up to the chain's are they its objects.
        DiffReport onChain = Build(
            Owned(Census(1, (Widget, 1000, 1 * MiB), (Bytes, 1000, 1 * MiB)), Top(2001, 2 * MiB), Child(2000, 2 * MiB), (BytesOwner, Leaf(1000, 1 * MiB))),
            Owned(Census(1, (Widget, 2000, 2 * MiB), (Bytes, 2000, 2 * MiB)), Top(4001, 4 * MiB), Child(4000, 4 * MiB), (BytesOwner, Leaf(2000, 2 * MiB))),
            Owned(Census(1, (Widget, 3000, 3 * MiB), (Bytes, 3000, 3 * MiB)), Top(6001, 6 * MiB), Child(6000, 6 * MiB), (BytesOwner, Leaf(3000, 3 * MiB))));
        Assert.Contains(
            "4.0 MiB and 4,000 objects more, all of the live heap's growth. The 4,000 objects it gained are of the 2 types that grew, all on its chain of references: App.Widget (+2,000 objects, +2.0 MiB) and System.Byte[] (+2,000 objects, +2.0 MiB).",
            onChain.Verdict.Text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void An_owner_can_grow_when_no_type_does()
    {
        DiffReport report = Build(
            Owned(Census(1, ("A", 10, 1 * MiB), ("B", 10, 1 * MiB)), Top(20, 1 * MiB)),
            Owned(Census(1, ("A", 10, 2 * MiB), ("B", 10, 1 * MiB)), Top(20, 2 * MiB)),
            Owned(Census(1, ("A", 10, 2 * MiB), ("B", 10, 2 * MiB)), Top(20, 3 * MiB)));

        Assert.DoesNotContain(report.Types.Items, t => t.Growing);
        Assert.Equal(DiffVerdictKind.Growth, report.Verdict.Kind);
        Assert.StartsWith("No type grew, but the static field App.Cache.Items kept more and more objects alive over the 3 dumps compared: 2.0 MiB more, all of the live heap's growth. The chain, each holding the next: App.Cache.", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_type_can_grow_when_no_owner_does_and_the_verdict_says_so()
    {
        DiffReport report = Build(
            Owned(Census(1, (Widget, 1000, 1 * MiB)), Top(1, 10)),
            Owned(Census(1, (Widget, 2000, 2 * MiB)), Top(1, 10)));

        Assert.Contains(" No owner grew.", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Owners_compare_only_when_every_compared_dump_has_them_and_the_verdict_says_when_one_does_not()
    {
        DiffReport report = Build(Owned(Census(1, (Widget, 1, 10)), Top(1, 10)), Census(1, (Widget, 1, 10)));

        Assert.Null(report.Owners);
        Assert.Contains("Owners were not compared: they could not be measured in 1 of the 2 dumps compared.", report.Verdict.Text, StringComparison.Ordinal);

        // A dump that was not compared has no owners to measure either way.
        Assert.NotNull(Build(Owned(Census(1)), NotCompared(1), Owned(Census(1))).Owners);
    }

    [Fact]
    public void Chains_are_the_growing_owners_whose_parent_is_not_growing_in_the_order_given()
    {
        static OwnerChange Change(string signature, string? parent, bool growing) => new()
        {
            Signature = signature,
            Parent = parent,
            Root = new OwnerRoot(RootKind.StaticField, CacheField),
            Steps = [new OwnerStep(CacheType, null)],
            Counts = [],
            Bytes = [],
            CountDelta = 0,
            BytesDelta = 0,
            BytesTrend = Trend.Grew,
            CountTrend = Trend.Grew,
            Growing = growing,
        };
        OwnerChange[] owners = [Change("b", null, true), Change("c", "b", true), Change("d", "x", false), Change("e", "d", true), Change("a", null, true)];

        var chains = new OwnerChains(owners);

        Assert.Equal(["b", "e", "a"], chains.Tops.Select(o => o.Signature));
        Assert.Same(owners[0], chains.TopOf(owners[1]));
        Assert.Same(owners[3], chains.TopOf(owners[3]));
    }

    [Fact]
    public void The_end_of_a_chain_follows_the_growing_owner_below_that_gained_the_most()
    {
        static OwnerChange Change(string signature, string? parent, long gained, bool growing = true) => new()
        {
            Signature = signature,
            Parent = parent,
            Root = new OwnerRoot(RootKind.StaticField, CacheField),
            Steps = [new OwnerStep(CacheType, null)],
            Counts = [],
            Bytes = [],
            CountDelta = 0,
            BytesDelta = gained,
            BytesTrend = Trend.Grew,
            CountTrend = Trend.Grew,
            Growing = growing,
        };
        OwnerChange[] owners = [Change("top", null, 30), Change("small", "top", 5), Change("large", "top", 20), Change("still", "large", 9, growing: false), Change("end", "large", 8)];

        var chains = new OwnerChains(owners);

        Assert.Same(owners[4], chains.EndOf(owners[0]));
        Assert.Same(owners[1], chains.EndOf(owners[1]));
    }

    [Fact]
    public void An_owner_is_described_by_its_root_and_steps_and_a_long_chain_by_its_ends()
    {
        OwnerStep[] steps = [new("A", null), new("B", "_b"), new("C", null), new("D", "_d")];

        Assert.Equal("static field App.Cache.Items > A > B > C", OwnerChains.Describe(new OwnerRoot(RootKind.StaticField, CacheField), steps[..3]));
        Assert.Equal("several roots > A > ... > D", OwnerChains.Describe(new OwnerRoot(RootKind.Multiple, null), steps));
        Assert.Equal("thread stacks > A", OwnerChains.Describe(new OwnerRoot(RootKind.Stack, null), steps[..1]));
        Assert.Equal("A > ... > D", OwnerChains.Describe(steps));
        Assert.Equal("finalizer queue > A", OwnerChains.Describe(new OwnerRoot(RootKind.FinalizerQueue, null), steps[..1]));

        OwnerStep[] longer = [.. steps, new("E", null), new("F", null), new("G", null)];
        Assert.Equal("thread stacks > A > B > C > D > E > F", OwnerChains.Describe(new OwnerRoot(RootKind.Stack, null), longer[..6], shown: 6));
        Assert.Equal("thread stacks > A > ... > D > E > F > G", OwnerChains.Describe(new OwnerRoot(RootKind.Stack, null), longer, shown: 6));
    }

    [Fact]
    public void Owner_signatures_of_different_versions_cannot_be_compared()
    {
        HeapCensus other = Owned(Census(1));
        other = other with { Heap = other.Heap! with { Owners = other.Heap.Owners! with { SignatureVersion = "dumpminer-owner-0" } } };

        Assert.Throws<ArgumentException>(() => DumpDiff.Compare([Owned(Census(1)), other], null, Stopwatch.GetTimestamp()));
    }

    [Fact]
    public void Each_owner_keeps_alive_its_own_objects_and_those_of_the_owners_below_it()
    {
        static RetainedOwner Owner(string signature, string? parent, int depth, long objects) =>
            new(signature, parent, new OwnerRoot(RootKind.StaticField, CacheField), [.. Enumerable.Repeat(new OwnerStep(Widget, null), depth)], 0, 0, objects);

        OwnerCensus census = OwnerCensus.Of(new RetainedOwners(
            OwnerSignatureVersion,
            4,
            0,
            false,
            [Owner("a", null, 1, 1), Owner("b", "a", 2, 3), Owner("d", "a", 2, 2), Owner("c", "b", 3, 5)]));

        Assert.Equal(11, census.Items["a"].RetainedCount);
        Assert.Equal(8, census.Items["b"].RetainedCount);
        Assert.Equal(5, census.Items["c"].RetainedCount);
        Assert.Equal(2, census.Items["d"].RetainedCount);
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

    [Fact]
    public void Markdown_shows_the_owners_that_changed_as_a_tree()
    {
        DiffReport report = Build(
            Owned(Census(1), Top(10, 1 * MiB), Child(9, 900_000)),
            Owned(Census(1), Top(20, 2 * MiB), Child(19, 1_900_000)),
            Owned(Census(1), Top(30, 3 * MiB), Child(29, 2_900_000)));
        using var writer = new StringWriter();

        MarkdownDiffWriter.Write(report, writer);

        string text = writer.ToString();
        Assert.Contains("## Owners that changed", text, StringComparison.Ordinal);
        Assert.Contains("- **growing** 1.0 MiB → 2.0 MiB → 3.0 MiB (2.0 MiB, 20 objects): static field App.Cache.Items > App.Cache\n", text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("\n  - **growing** 878.9 KiB → 1.8 MiB → 2.8 MiB (1.9 MiB, 20 objects): \\_items: App.Widget\n", text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    // CI validates this file against the published schema; locally the test only writes it.
    [Fact]
    public void Sample_output_is_written_for_schema_validation()
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_SAMPLE_OUTPUT");
        Assert.SkipWhen(root is null, "Set DUMPMINER_SAMPLE_OUTPUT to a directory to write the sample outputs.");

        string directory = Directory.CreateDirectory(Path.Combine(root, "diff")).FullName;
        DiffReport report = Build(
            Owned(Census(1, (Widget, 1000, 32_000), (Bytes, 1, 10)), Top(1000, 32_000), Child(999, 31_000)),
            NotCompared(1),
            Owned(Census(1, (Widget, 3000, 96_000)), Top(3000, 96_000), Child(2999, 95_000)));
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
        0,
        null);

    private const string OwnerSignatureVersion = "dumpminer-owner-1";
    private const string TopOwner = "00000000000000a1";
    private const string ChildOwner = "00000000000000b2";
    private const string BytesOwner = "00000000000000c3";
    private const string CacheField = "App.Cache.Items";
    private const string CacheType = "App.Cache";

    // A static field holds an App.Cache, which holds App.Widget objects through its _items field.
    private static (string Signature, OwnerTotal Owner) Top(long count, long bytes) =>
        (TopOwner, new OwnerTotal(null, new OwnerRoot(RootKind.StaticField, CacheField), new OwnerStep(CacheType, null), bytes, count));

    private static (string Signature, OwnerTotal Owner) Child(long count, long bytes) =>
        (ChildOwner, new OwnerTotal(TopOwner, new OwnerRoot(RootKind.StaticField, CacheField), new OwnerStep(Widget, "_items"), bytes, count));

    // Each App.Widget holds a byte array through its _buffer field.
    private static OwnerTotal Leaf(long count, long bytes) =>
        new(ChildOwner, new OwnerRoot(RootKind.StaticField, CacheField), new OwnerStep(Bytes, "_buffer"), bytes, count);

    private static HeapCensus Owned(HeapCensus census, params (string Signature, OwnerTotal Owner)[] owners) => census with
    {
        Heap = census.Heap! with { Owners = new OwnerCensus(OwnerSignatureVersion, owners.ToDictionary(o => o.Signature, o => o.Owner, StringComparer.Ordinal)) },
    };

    private static HeapCensus NotCompared(int? processId) =>
        new(Summary(), processId, null, NotComparedReason.HeapNotInDump, "It was not compared because the dump does not hold the whole managed heap.", 1);

    private static DumpSummary Summary() => new("/dumps/x.dmp", DumpOS.Linux, "X64", []);
}
