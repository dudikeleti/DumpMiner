// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>types</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class TypesCommandTests
{
    [Fact]
    public void The_types_add_up_to_the_live_heap_that_retained_measures()
    {
        string dump = CorpusDump("dump.dmp");
        TypeReport report = Types(dump, "--top", "0");
        var (exitCode, json, error) = Run("retained", dump, "--json", "--top", "1");
        Assert.True(exitCode == CliApp.Success, error);
        RetainedHeap retained = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.RetainedReport)!.Heap!;

        Assert.Equal((AnalysisReport.CurrentSchemaVersion, AnalysisStatus.Complete, null), (report.SchemaVersion, report.Status, report.ReasonCode));
        LiveHeapTotals heap = report.Heap!;
        LiveTypes types = report.Types!;
        Assert.Equal((retained.LiveObjects, retained.LiveBytes), (heap.LiveObjects, heap.LiveBytes));
        Assert.Equal((heap.LiveObjects, heap.LiveBytes), (types.Items.Sum(t => t.Count), types.Items.Sum(t => t.Bytes)));
        Assert.Equal((heap.TypeCount, heap.TypeCount, false), (types.Total, types.Items.Count, types.Truncated));
        Assert.Equal(types.Items.Count, types.Items.Select(t => t.Type).Distinct().Count());
        Assert.Equal(types.Items.OrderByDescending(t => t.Bytes).ThenBy(t => t.Type, StringComparer.Ordinal), types.Items);

        // The cache holds 64 arrays of 1 MiB.
        LiveType largest = types.Items[0];
        Assert.Equal("System.Byte[]", largest.Type);
        Assert.InRange(largest.Bytes, 64L << 20, heap.LiveBytes);
    }

    [Fact]
    public void Top_min_bytes_and_name_select_the_types()
    {
        string dump = CorpusDump("dump.dmp");
        LiveType[] all = [.. Types(dump, "--top", "0").Types!.Items];

        TypeReport report = Types(dump, "--top", "2", "--min-bytes", "100", "--name", "SYSTEM.");

        LiveType[] expected = [.. all.Where(t => t.Bytes >= 100 && t.Type.Contains("system.", StringComparison.OrdinalIgnoreCase))];
        Assert.Equal(new TypeThresholds(2, 100, "SYSTEM."), report.Thresholds);
        Assert.Equal((expected.Length, true), (report.Types!.Total, report.Types.Truncated));
        Assert.Equal(expected.Take(2), report.Types.Items);
    }

    [Fact]
    public void The_types_come_a_page_at_a_time()
    {
        string dump = CorpusDump("dump.dmp");
        LiveTypes all = Types(dump, "--top", "0").Types!;

        LiveTypes first = Types(dump, "--top", "5").Types!;
        LiveTypes rest = Types(dump, "--skip", "5", "--top", "0").Types!;
        LiveTypes past = Types(dump, "--skip", all.Total.ToString(CultureInfo.InvariantCulture)).Types!;

        Assert.True(all.Total > 5, $"{all.Total} types.");
        Assert.Equal((all.Total, all.Total, all.Total), (first.Total, rest.Total, past.Total));
        Assert.Equal((0, 5, all.Total), (first.Skip, rest.Skip, past.Skip));
        Assert.Equal((true, false, false), (first.Truncated, rest.Truncated, past.Truncated));
        Assert.Equal(all.Items, [.. first.Items, .. rest.Items]);
        Assert.Empty(past.Items);

        var (exitCode, markdown, _) = Run("types", dump, "--skip", "5", "--top", "3");
        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"Types 6 to 8 of the {all.Total:N0}, largest first."), markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void The_markdown_report_is_a_table_of_the_largest_types()
    {
        var (exitCode, markdown, _) = Run("types", CorpusDump("dump.dmp"), "--top", "3");

        Assert.Equal(CliApp.Success, exitCode);
        Assert.StartsWith("# Live objects of dump.dmp by type", markdown, StringComparison.Ordinal);
        Assert.Contains("The largest 3 of the ", markdown, StringComparison.Ordinal);
        Assert.Contains("| Bytes | Objects | Type |", markdown, StringComparison.Ordinal);
        Assert.Contains(@"| System.Byte\[\] |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dump_without_the_heap_gives_a_failed_report_without_types()
    {
        var (exitCode, json, _) = Run("types", CorpusDump("dump.mini.dmp"), "--json");

        Assert.Equal(CliApp.Incomplete, exitCode);
        TypeReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.TypeReport)!;
        Assert.Equal((AnalysisStatus.Failed, OutcomeReason.HeapNotInDump), (report.Status, report.ReasonCode));
        Assert.Null(report.Heap);
        Assert.Null(report.Types);
    }

    [Theory]
    [InlineData("--top", "-1")]
    [InlineData("--top", "abc")]
    [InlineData("--skip", "-1")]
    [InlineData("--min-bytes", "-1")]
    [InlineData("--min-bytes", "9223372036854775808")]
    public void A_limit_that_is_not_a_whole_number_from_0_is_a_usage_error(string option, string value)
    {
        var (exitCode, json, _) = Run("types", "missing.dmp", option, value, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    private static TypeReport Types(string dump, params string[] options)
    {
        var (exitCode, json, error) = Run(["types", dump, "--json", .. options]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.TypeReport)!;
    }

    private static string CorpusDump(string file)
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");
        return Path.Combine(root, "large-object-cache.net11.0", file);
    }
}
