// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// Runs <c>handles</c>, <c>finalizer</c>, <c>segments</c>, <c>exceptions</c> and <c>objects --min-bytes</c> on real
/// dumps from the generated corpus; skipped when there is none. The values SOS prints for the same dumps are checked in
/// the corpus tests.
/// </summary>
public sealed class HeapListCommandTests
{
    private const string Finalizer = "blocked-finalizer.net11.0";
    private const string Handled = "handled-exception.net11.0";
    private const string Crash = "unhandled-exception.net11.0";
    private const string Cache = "large-object-cache.net11.0";

    // The runtime allocates these at startup, so that it can throw them when it cannot allocate.
    private static readonly string[] Preallocated = ["System.OutOfMemoryException", "System.StackOverflowException", "System.ExecutionEngineException"];

    [Fact]
    public void The_handles_add_up_to_their_kinds_and_a_kind_filter_lists_only_that_kind()
    {
        string dump = CorpusDump(Finalizer);
        HandleReport all = Read(AnalysisJsonContext.Default.HandleReport, "handles", dump, "--top", "0");
        HandleReport dependent = Read(AnalysisJsonContext.Default.HandleReport, "handles", dump, "--kind", "dependent", "--top", "0");

        Assert.Equal((AnalysisStatus.Complete, null), (all.Status, all.ReasonCode));
        GCHandleEntry[] handles = [.. all.Handles!.Items];
        Assert.Equal(all.Kinds.Sum(k => k.Count), handles.Length);
        Assert.Equal(
            all.Kinds.Select(k => (k.Kind, k.Count)).OrderBy(k => k.Kind),
            handles.GroupBy(h => h.Kind).Select(g => (g.Key, g.Count())).OrderBy(k => k.Key));
        Assert.Equal(handles.Length, handles.Select(h => h.Address).Distinct().Count());
        // A dependent handle whose dependent object was let go of names none, as SOS shows 0 for it.
        Assert.All(handles.Where(h => h.Dependent is not null), h => Assert.Equal(GCHandleKind.Dependent, h.Kind));
        Assert.All(handles, h => Assert.Null(h.ReferenceCount));

        Assert.Equal(all.Kinds, dependent.Kinds);
        Assert.Equal(handles.Where(h => h.Kind == GCHandleKind.Dependent), dependent.Handles!.Items);
        Assert.NotEmpty(dependent.Handles.Items);
    }

    [Fact]
    public void A_blocked_finalizer_leaves_the_wrappers_queued_and_the_types_count_every_object()
    {
        string dump = CorpusDump(Finalizer);
        FinalizerQueueReport report = Read(AnalysisJsonContext.Default.FinalizerQueueReport, "finalizer", dump, "--top", "0");
        FinalizerQueueReport ready = Read(AnalysisJsonContext.Default.FinalizerQueueReport, "finalizer", dump, "--ready", "--top", "0");

        Assert.Equal((AnalysisStatus.Complete, null), (report.Status, report.ReasonCode));
        Assert.NotNull(report.FinalizerThread);
        FinalizableType wrapper = Assert.Single(report.Types, t => t.Type == "DumpMiner.Corpus.Scenarios.Interop.NativeHandleWrapper");
        Assert.Equal((10_000L, 0L), (wrapper.Ready, wrapper.Registered));
        Assert.Equal((report.Ready, report.Registered), (report.Types.Sum(t => t.Ready), report.Types.Sum(t => t.Registered)));
        Assert.Equal(report.Ready + report.Registered, report.Objects!.Total);
        Assert.Equal(report.Types.Sum(t => t.Bytes), report.Objects.Items.Sum(o => o.Size));

        // The queued objects come first, in the order the queue stores them.
        Assert.Equal(report.Objects.Items.OrderByDescending(o => o.Ready), report.Objects.Items);
        Assert.Equal(report.Objects.Items.Where(o => o.Ready), ready.Objects!.Items);
        Assert.Equal(report.Ready, ready.Objects.Total);
    }

    [Fact]
    public void A_type_filter_and_a_page_select_the_objects_of_one_type()
    {
        string dump = CorpusDump(Finalizer);
        const string Wrapper = "DumpMiner.Corpus.Scenarios.Interop.NativeHandleWrapper";

        FinalizerQueueReport page = Read(AnalysisJsonContext.Default.FinalizerQueueReport, "finalizer", dump, "--type", Wrapper, "--skip", "10", "--top", "5");

        Assert.Equal((10_000L, 10, true, 5), (page.Objects!.Total, page.Objects.Skip, page.Objects.Truncated, page.Objects.Items.Count));
        Assert.All(page.Objects.Items, o => Assert.Equal((Wrapper, true), (o.Type, o.Ready)));
    }

    [Fact]
    public void The_segments_add_up_to_their_kinds_and_hold_every_object()
    {
        string dump = CorpusDump(Cache);
        SegmentReport report = Read(AnalysisJsonContext.Default.SegmentReport, "segments", dump);
        ObjectListReport arrays = Read(AnalysisJsonContext.Default.ObjectListReport, "objects", dump, "--type", "System.Byte[]", "--top", "0");

        Assert.Equal((AnalysisStatus.Complete, null, false, true, 1), (report.Status, report.ReasonCode, report.Server, report.Regions, report.Heaps));
        Assert.Equal(
            report.Kinds,
            report.Segments.Items.GroupBy(s => s.Kind).OrderBy(g => g.Key)
                .Select(g => new SegmentKindTotal(g.Key, g.Count(), g.Sum(s => s.AllocatedBytes), g.Sum(s => s.CommittedBytes), g.Sum(s => s.ReservedBytes))));
        Assert.All(report.Segments.Items, s =>
        {
            ulong start = Address(s.Start), allocated = Address(s.Allocated), committed = Address(s.Committed), reserved = Address(s.Reserved);
            Assert.True(start <= allocated && allocated <= committed && committed <= reserved, $"{s.Address}: {s.Start} {s.Allocated} {s.Committed} {s.Reserved}");
            Assert.Equal((long)(allocated - start), s.AllocatedBytes);
            Assert.True(s.CommittedBytes <= s.ReservedBytes, s.Address);
        });

        // The cache's 64 arrays of 1 MiB are in the large object heap.
        Assert.All(arrays.Objects!.Items.Where(o => o.Size > 85_000), o => Assert.Single(report.Segments.Items, s => s.Kind == SegmentKind.Large && Address(s.Start) <= Address(o.Address) && Address(o.Address) < Address(s.Allocated)));
        Assert.True(report.Kinds.Single(k => k.Kind == SegmentKind.Large).AllocatedBytes >= 64 * ((1L << 20) + 24));
    }

    [Fact]
    public void The_segments_come_a_page_at_a_time_and_their_kinds_count_every_one()
    {
        string dump = CorpusDump(Cache);
        SegmentReport all = Read(AnalysisJsonContext.Default.SegmentReport, "segments", dump);

        SegmentReport first = Read(AnalysisJsonContext.Default.SegmentReport, "segments", dump, "--top", "3");
        SegmentReport rest = Read(AnalysisJsonContext.Default.SegmentReport, "segments", dump, "--skip", "3");
        SegmentReport past = Read(AnalysisJsonContext.Default.SegmentReport, "segments", dump, "--skip", all.Segments.Total.ToString(CultureInfo.InvariantCulture), "--top", "3");

        int total = all.Segments.Items.Count;
        Assert.True(total > 3, $"{total} segments.");
        Assert.Equal((total, 0, false), (all.Segments.Total, all.Segments.Skip, all.Segments.Truncated));
        Assert.Equal(
            ((total, 0, true), (total, 3, false), (total, total, false)),
            ((first.Segments.Total, first.Segments.Skip, first.Segments.Truncated), (rest.Segments.Total, rest.Segments.Skip, rest.Segments.Truncated), (past.Segments.Total, past.Segments.Skip, past.Segments.Truncated)));
        Assert.Equal(all.Segments.Items, [.. first.Segments.Items, .. rest.Segments.Items]);
        Assert.Empty(past.Segments.Items);
        Assert.All([first, rest, past], page => Assert.Equal(all.Kinds, page.Kinds));

        var (exitCode, markdown, _) = Run("segments", dump, "--skip", "3", "--top", "2");
        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $" in {total:N0} regions"), markdown, StringComparison.Ordinal);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"Regions 4 to 5 of {total:N0}."), markdown, StringComparison.Ordinal);
        Assert.Contains($"| {all.Segments.Items[3].Address} |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain($"| {all.Segments.Items[0].Address} |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_handled_exception_is_listed_with_its_throw_site_and_the_one_in_flight_with_its_thread()
    {
        ExceptionListReport report = Read(AnalysisJsonContext.Default.ExceptionListReport, "exceptions", CorpusDump(Handled), "--top", "0");

        Assert.Equal((AnalysisStatus.Complete, null), (report.Status, report.ReasonCode));
        ExceptionEntry[] formats = [.. report.Exceptions!.Items.Where(e => e.Type == "System.FormatException")];
        Assert.Equal(2, formats.Length);
        Assert.All(formats, e => Assert.Equal(("The input string 'n/a' was not in a correct format.", unchecked((int)0x80131537)), (e.Message, e.HResult)));
        Assert.All(formats, e => Assert.StartsWith("System.Number.ThrowFormatException", e.ThrowSite?.Name, StringComparison.Ordinal));
        Assert.All(formats, e => Assert.True(e.FrameCount >= 2, e.Address));

        // The Retrier thread waits inside its catch block, so its exception is in flight; the Importer's is not.
        ExceptionEntry inFlight = Assert.Single(formats, e => e.Thread is not null);
        Assert.Same(inFlight, report.Exceptions.Items[0]);
        Assert.True(inFlight.Live);

        Assert.All(Preallocated, type => Assert.Single(report.Exceptions.Items, e => e.Type == type));
        Assert.Equal(report.Exceptions.Total, report.Types.Sum(t => t.Count));
    }

    [Fact]
    public void A_crash_lists_the_unhandled_exception_first_with_the_crashing_thread()
    {
        ExceptionListReport report = Read(AnalysisJsonContext.Default.ExceptionListReport, "exceptions", CorpusDump(Crash), "--top", "1");

        ExceptionEntry thrown = Assert.Single(report.Exceptions!.Items);
        Assert.Equal(("System.NullReferenceException", 4), (thrown.Type, thrown.Thread?.ManagedThreadId));
        Assert.Equal("DumpMiner.Corpus.Scenarios.Orders.OrderService.Apply", thrown.ThrowSite?.Name);
        Assert.True(report.Exceptions.Truncated);
    }

    [Fact]
    public void An_exception_that_came_with_a_stack_as_text_names_the_method_it_was_first_thrown_in()
    {
        var (exitCode, markdown, _) = Run("exceptions", CorpusDump("logged-exceptions.net11.0"), "--type", "System.IO.IOException");

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains("  - First thrown in com.acme.billing.Ledger.post, by the stack that .NET kept as text\n  - Thrown in DumpMiner.Corpus.Scenarios.Failures.Relay.Receive, 4 frames", markdown.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_live_filter_leaves_out_garbage_and_a_type_filter_other_types()
    {
        string dump = CorpusDump(Handled);
        ExceptionListReport all = Read(AnalysisJsonContext.Default.ExceptionListReport, "exceptions", dump, "--top", "0");
        ExceptionListReport live = Read(AnalysisJsonContext.Default.ExceptionListReport, "exceptions", dump, "--live", "--top", "0");
        ExceptionListReport formats = Read(AnalysisJsonContext.Default.ExceptionListReport, "exceptions", dump, "--type", "System.FormatException", "--top", "0");

        Assert.Equal(all.Exceptions!.Items.Where(e => e.Live), live.Exceptions!.Items);
        Assert.Equal(all.Exceptions.Items.Where(e => e.Type == "System.FormatException"), formats.Exceptions!.Items);
        Assert.Equal(all.Types, formats.Types);
    }

    [Fact]
    public void Objects_from_a_size_on_are_the_largest_of_every_type()
    {
        string dump = CorpusDump(Cache);
        ObjectListReport large = Read(AnalysisJsonContext.Default.ObjectListReport, "objects", dump, "--min-bytes", "100000", "--top", "0");
        ObjectListReport arrays = Read(AnalysisJsonContext.Default.ObjectListReport, "objects", dump, "--type", "System.Byte[]", "--min-bytes", "100000", "--top", "0");

        Assert.Equal((null, 100_000L), (large.Type, large.MinBytes));
        Assert.Equal(64, large.Objects!.Total);
        Assert.All(large.Objects.Items, o => Assert.Equal(("System.Byte[]", (1L << 20) + 24), (o.Type, o.Size)));
        Assert.Equal(large.Objects.Items, arrays.Objects!.Items);
        Assert.Equal(large.Objects.Items.Sum(o => o.Size), large.Objects.Bytes);
    }

    [Theory]
    [InlineData("handles")]
    [InlineData("finalizer", "--ready")]
    [InlineData("exceptions", "--live")]
    public void A_dump_without_the_heap_gives_a_failed_list(string command, params string[] options)
    {
        var (exitCode, json, _) = Run([command, CorpusDump(Finalizer, "dump.mini.dmp"), "--json", .. options]);

        Assert.Equal(CliApp.Incomplete, exitCode);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(("failed", "heap-not-in-dump"), (document.RootElement.GetProperty("status").GetString(), document.RootElement.GetProperty("reasonCode").GetString()));
    }

    [Theory]
    [InlineData("handles", "--kind", "unknown")]
    [InlineData("handles", "--kind", "strongest")]
    [InlineData("handles", "--top", "-1")]
    [InlineData("finalizer", "--skip", "-1")]
    [InlineData("exceptions", "--top", "-1")]
    [InlineData("segments", "--top", "-1")]
    [InlineData("segments", "--skip", "-1")]
    [InlineData("objects", "--min-bytes", "-1")]
    public void A_bad_option_is_a_usage_error(params string[] args)
    {
        var (exitCode, json, _) = Run([args[0], "missing.dmp", .. args[1..], "--json"]);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    private static T Read<T>(JsonTypeInfo<T> type, params string[] args)
    {
        var (exitCode, json, error) = Run([.. args, "--json"]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, type)!;
    }

    private static ulong Address(string text) => Convert.ToUInt64(text, 16);
}
