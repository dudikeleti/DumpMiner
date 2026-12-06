// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Memory;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>memory</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class MemoryCommandTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dumpminer-memory-cli-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_dump_with_the_heap_is_measured_completely()
    {
        var (exitCode, json, _) = Run("memory", CorpusDump("dump.dmp"), "--json", "--offline", "--symbol-cache", Cache);

        Assert.Equal(CliApp.Success, exitCode);
        MemoryReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.MemoryReport)!;
        Assert.Equal((MemoryReport.CurrentSchemaVersion, AnalysisStatus.Complete, null), (report.SchemaVersion, report.Status, report.ReasonCode));
        Assert.Equal(report.Totals.CommittedBytes, report.Categories.Aggregate((ulong?)0, static (sum, c) => sum + c.Bytes));
        Assert.NotNull(report.Categories.Single(c => c.Category == MemoryCategory.ManagedHeap).FreeBytes);
    }

    [Fact]
    public void Without_free_space_the_heap_is_not_walked()
    {
        var (exitCode, json, _) = Run("memory", CorpusDump("dump.dmp"), "--format", "json", "--no-free-space", "--offline", "--symbol-cache", Cache);

        Assert.Equal(CliApp.Success, exitCode);
        MemoryReport report = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.MemoryReport)!;
        Assert.Null(report.Categories.Single(c => c.Category == MemoryCategory.ManagedHeap).FreeBytes);
        Assert.Equal(0, report.Timing.HeapWalkMs);
    }

    [Fact]
    public void A_minidump_gives_a_partial_report_that_says_what_it_lacks()
    {
        string output = Path.Combine(_directory, "memory.json");

        var (exitCode, _, _) = Run("memory", CorpusDump("dump.mini.dmp"), "--json", "--output", output, "--offline", "--symbol-cache", Cache);

        Assert.Equal(CliApp.Incomplete, exitCode);
        MemoryReport report = JsonSerializer.Deserialize(File.ReadAllText(output), AnalysisJsonContext.Default.MemoryReport)!;
        Assert.Equal(AnalysisStatus.Partial, report.Status);
        Assert.Contains(report.ReasonCode, (OutcomeReason?[])[OutcomeReason.MemoryMapNotInDump, OutcomeReason.MemoryNotInDump]);
        Assert.NotNull(report.Note);
    }

    [Fact]
    public void Text_output_lists_the_categories()
    {
        var (exitCode, output, _) = Run("memory", CorpusDump("dump.dmp"), "--offline", "--symbol-cache", Cache);

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains("| managed heap |", output, StringComparison.Ordinal);
        Assert.Contains("| native unclaimed |", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_dump_is_an_input_error()
    {
        var (exitCode, json, _) = Run("memory", Path.Combine(_directory, "missing.dmp"), "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.DumpNotFound, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public void Output_that_is_the_dump_is_refused()
    {
        string dump = Path.Combine(_directory, "app.dmp");
        File.WriteAllText(dump, "not a dump");

        var (exitCode, json, _) = Run("memory", dump, "--json", "--output", dump);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.OutputNotWritable, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
        Assert.Equal("not a dump", File.ReadAllText(dump));
    }

    private string Cache => Path.Combine(_directory, "cache");

    private static string CorpusDump(string file)
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");
        return Path.Combine(root, "idle.net11.0", file);
    }
}
