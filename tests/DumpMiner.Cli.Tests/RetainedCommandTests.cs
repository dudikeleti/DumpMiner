// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>retained</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class RetainedCommandTests
{
    private const string CacheField = "DumpMiner.Corpus.Scenarios.Reporting.ReportCache.Entries";

    [Fact]
    public void The_json_report_names_the_field_that_holds_the_cache()
    {
        var (exitCode, json, _) = Run("retained", CorpusDump("dump.dmp"), "--json", "--top", "3");

        Assert.Equal(CliApp.Success, exitCode);
        RetainedReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.RetainedReport)!;
        Assert.Equal((AnalysisReport.CurrentSchemaVersion, AnalysisStatus.Complete, null), (report.SchemaVersion, report.Status, report.ReasonCode));
        RetainedHeap heap = report.Heap!;
        Assert.InRange(heap.SharedBytes, 0, heap.LiveBytes);

        RetainedRoot root = report.Roots!.Items[0];
        Assert.Equal((RootKind.StaticField, CacheField), (root.Kind, root.Name));
        Assert.True(root.RetainedBytes >= 64 << 20, $"{root.RetainedBytes} bytes");

        // The owners of a list of arrays nest: the list, its array, and the arrays in it.
        RetainedOwner[] owners = [.. report.Owners!.Items];
        Assert.Equal(3, owners.Length);
        Assert.Equal(new OwnerRoot(RootKind.StaticField, CacheField), owners[0].Root);
        Assert.Equal(root.RetainedBytes, owners[0].RetainedBytes);
        Assert.Null(owners[0].Parent);
        Assert.Equal(owners[0].Signature, owners[1].Parent);
        Assert.Equal(owners[1].Signature, owners[2].Parent);
        Assert.Equal("System.Byte[]", owners[2].Steps[^1].Type);
        Assert.Equal(64, owners[2].ObjectCount);
        Assert.All(owners, o => Assert.Matches("^[0-9a-f]{16}$", o.Signature));
        Assert.Equal("dumpminer-owner-1", report.Owners.SignatureVersion);
        Assert.True(report.Timing.GraphMs > 0 && report.Timing.DominatorsMs > 0);
    }

    [Fact]
    public void Top_lists_the_largest_and_counts_the_rest()
    {
        var (exitCode, json, _) = Run("retained", CorpusDump("dump.dmp"), "--json", "--top", "1", "--min-bytes", "0");

        Assert.Equal(CliApp.Success, exitCode);
        RetainedReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.RetainedReport)!;
        Assert.Equal(new RetainedThresholds(1, 0), report.Thresholds);
        RetainedRoots roots = report.Roots!;
        Assert.Equal((1, true, report.Heap!.RootCount), (roots.Items.Count, roots.Truncated, roots.Total));
        Assert.Equal(CacheField, roots.Items[0].Name);
        RetainedOwners owners = report.Owners!;
        Assert.Equal((1, true), (owners.Items.Count, owners.Truncated));
        Assert.True(owners.Total > 100, $"{owners.Total} owners");
    }

    [Fact]
    public void Skip_leaves_out_the_largest_roots_and_owners_and_says_so()
    {
        RetainedReport first = Retained("--top", "3", "--min-bytes", "0");
        RetainedReport page = Retained("--skip", "1", "--top", "2", "--min-bytes", "0");

        Assert.Equal((first.Roots!.Total, 1), (page.Roots!.Total, page.Roots.Skip));
        Assert.Equal(first.Roots.Items.Skip(1), page.Roots.Items);
        Assert.Equal((first.Owners!.Total, 1), (page.Owners!.Total, page.Owners.Skip));
        Assert.Equal(first.Owners.Items.Skip(1).Select(o => (o.Signature, o.RetainedBytes)), page.Owners.Items.Select(o => (o.Signature, o.RetainedBytes)));

        // Past the end, the page is empty, starts at the end, and nothing follows it.
        RetainedReport past = Retained("--skip", "100000000", "--min-bytes", "0");
        Assert.Equal((past.Roots!.Total, 0, false), (past.Roots.Skip, past.Roots.Items.Count, past.Roots.Truncated));
        Assert.Equal((past.Owners!.Total, 0, false), (past.Owners.Skip, past.Owners.Items.Count, past.Owners.Truncated));

        static RetainedReport Retained(params string[] options)
        {
            var (exitCode, json, _) = Run(["retained", CorpusDump("dump.dmp"), "--json", .. options]);
            Assert.Equal(CliApp.Success, exitCode);
            return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.RetainedReport)!;
        }
    }

    [Fact]
    public void The_markdown_report_shows_the_owner_tree()
    {
        var (exitCode, markdown, _) = Run("retained", CorpusDump("dump.dmp"));

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains($"| static field {CacheField} |", markdown, StringComparison.Ordinal);
        Assert.Contains("    - ", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dump_without_the_heap_gives_a_failed_report_without_a_heap()
    {
        var (exitCode, json, _) = Run("retained", CorpusDump("dump.mini.dmp"), "--json");

        Assert.Equal(CliApp.Incomplete, exitCode);
        RetainedReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.RetainedReport)!;
        Assert.Equal((AnalysisStatus.Failed, OutcomeReason.HeapNotInDump), (report.Status, report.ReasonCode));
        Assert.Null(report.Heap);
        Assert.Null(report.Roots);
        Assert.Null(report.Owners);
        Assert.Null(report.Timing.GraphMs);
        Assert.Null(report.Timing.DominatorsMs);
    }

    [Theory]
    [InlineData("--top", "-1")]
    [InlineData("--top", "abc")]
    [InlineData("--top", "2147483648")]
    [InlineData("--min-bytes", "-1")]
    [InlineData("--min-bytes", "1.5")]
    [InlineData("--min-bytes", "9223372036854775808")]
    public void A_limit_that_is_not_a_whole_number_from_0_is_a_usage_error(string option, string value)
    {
        var (exitCode, json, _) = Run("retained", "missing.dmp", option, value, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public void The_dump_is_never_the_output()
    {
        string dump = CorpusDump("dump.dmp");

        var (exitCode, json, _) = Run("retained", dump, "-o", dump, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.OutputNotWritable, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    private static string CorpusDump(string file)
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");
        return Path.Combine(root, "large-object-cache.net11.0", file);
    }
}
