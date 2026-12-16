// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>whatif</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class WhatIfCommandTests
{
    private const string CacheField = "DumpMiner.Corpus.Scenarios.Reporting.ReportCache.Entries";

    [Fact]
    public void Cutting_the_cache_field_frees_what_the_retained_report_says_it_retains()
    {
        var (_, retainedJson, _) = Run("retained", CorpusDump("dump.dmp"), "--json", "--top", "1");
        RetainedRoot root = JsonSerializer.Deserialize(retainedJson, AnalysisJsonContext.Default.RetainedReport)!.Roots!.Items[0];

        var (exitCode, json, _) = Run("whatif", CorpusDump("dump.dmp"), "--cut", $"root:{CacheField}", "--json");

        Assert.Equal(CliApp.Success, exitCode);
        WhatIfReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.WhatIfReport)!;
        Assert.Equal([new WhatIfCut($"root:{CacheField}", 1)], report.Cuts);
        Assert.Equal(root.RetainedBytes, report.Freed!.Bytes);
        Assert.Equal(report.Before!.LiveBytes - root.RetainedBytes, report.After!.LiveBytes);
        Assert.Equal(("System.Byte[]", 64), (report.Freed.Types.Items[0].Type, report.Freed.Types.Items[0].Objects));
        Assert.Empty(report.Owners!.Items);
        Assert.True(report.Timing.GraphMs > 0 && report.Timing.WhatIfMs > 0);
    }

    [Fact]
    public void Cuts_are_removed_together_and_each_says_what_it_matched()
    {
        var (exitCode, json, _) = Run(
            "whatif", CorpusDump("dump.dmp"), "--json",
            "--cut", "field:System.Collections.Generic.List<System.Byte[]>._items",
            "--cut", $"root:{CacheField}");

        Assert.Equal(CliApp.Success, exitCode);
        WhatIfReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.WhatIfReport)!;
        Assert.Equal([1L, 1L], report.Cuts.Select(c => c.MatchedReferences));
        Assert.Equal(66, report.Freed!.Objects);
    }

    [Fact]
    public void Skip_leaves_out_the_types_that_free_the_most()
    {
        WhatIfReport all = WhatIf("--min-bytes", "0", "--top", "0");
        WhatIfReport page = WhatIf("--min-bytes", "0", "--skip", "1");

        FreedTypes types = page.Freed!.Types;
        Assert.True(all.Freed!.Types.Total > 1, $"{all.Freed.Types.Total} freed types");
        Assert.Equal((all.Freed.Types.Total, 1), (types.Total, types.Skip));
        Assert.Equal(all.Freed.Types.Items.Skip(1), types.Items);
        Assert.Equal((all.Owners!.Total, Math.Min(1, all.Owners.Total)), (page.Owners!.Total, page.Owners.Skip));

        static WhatIfReport WhatIf(params string[] options)
        {
            var (exitCode, json, _) = Run(["whatif", CorpusDump("dump.dmp"), "--cut", $"root:{CacheField}", "--json", .. options]);
            Assert.Equal(CliApp.Success, exitCode);
            return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.WhatIfReport)!;
        }
    }

    [Fact]
    public void The_markdown_report_shows_what_is_freed()
    {
        var (exitCode, markdown, _) = Run("whatif", CorpusDump("dump.dmp"), "--cut", $"root:{CacheField}");

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains("## Freed", markdown, StringComparison.Ordinal);
        Assert.Contains("| 64.0 MiB | 64 | System.Byte\\[\\] |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cut_that_matches_nothing_in_the_dump_is_a_usage_error()
    {
        var (exitCode, json, _) = Run("whatif", CorpusDump("dump.dmp"), "--cut", "root:Shop.Missing.Field", "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        ErrorReport error = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!;
        Assert.Equal(ErrorCode.InvalidArguments, error.Error.Code);
        Assert.Contains("root:Shop.Missing.Field", error.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dump_without_the_heap_gives_a_failed_report_that_lists_the_cuts()
    {
        var (exitCode, json, _) = Run("whatif", CorpusDump("dump.mini.dmp"), "--cut", $"root:{CacheField}", "--json");

        Assert.Equal(CliApp.Incomplete, exitCode);
        WhatIfReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.WhatIfReport)!;
        Assert.Equal((AnalysisStatus.Failed, OutcomeReason.HeapNotInDump), (report.Status, report.ReasonCode));
        Assert.Equal([new WhatIfCut($"root:{CacheField}", null)], report.Cuts);
        Assert.Null(report.Freed);
        Assert.Null(report.Timing.WhatIfMs);
    }

    [Theory]
    [InlineData("--cut", "Shop.Cache.Entries")]
    [InlineData("--cut", "owner:xyz")]
    [InlineData("--top", "-1")]
    [InlineData("--skip", "-1")]
    public void A_malformed_option_is_a_usage_error(string option, string value)
    {
        var (exitCode, json, _) = Run("whatif", "missing.dmp", "--cut", "root:A.B", option, value, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public void A_cut_is_required()
    {
        var (exitCode, json, _) = Run("whatif", "missing.dmp", "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    private static string CorpusDump(string file)
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");
        return Path.Combine(root, "large-object-cache.net11.0", file);
    }
}
