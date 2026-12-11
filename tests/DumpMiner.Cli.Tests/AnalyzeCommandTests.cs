// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs the command-line tool on a real dump from the generated corpus; skipped when there is none.</summary>
public sealed class AnalyzeCommandTests
{
    [Fact]
    public void Markdown_report_goes_to_standard_output()
    {
        var (exitCode, output, _) = Run("analyze", CorpusDump());

        Assert.Equal(CliApp.Success, exitCode);
        Assert.StartsWith("# DumpMiner analysis of dump.dmp", output, StringComparison.Ordinal);
        Assert.Contains("Thread", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Report_is_written_to_the_output_file()
    {
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var (exitCode, output, error) = Run("analyze", CorpusDump(), "--json", "-o", file);

            Assert.Equal(CliApp.Success, exitCode);
            Assert.Empty(output);
            Assert.Contains("Report written to", error, StringComparison.Ordinal);
            AnalysisReport report = JsonSerializer.Deserialize(File.ReadAllText(file), AnalysisJsonContext.Default.AnalysisReport)!;
            Assert.Equal(RuleOutcome.Found, Assert.Single(report.Rules, r => r.RuleId == "DM0002").Outcome);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Unwritable_output_is_reported()
    {
        var (exitCode, output, _) = Run("analyze", CorpusDump(), "--format", "sarif", "-o", Path.GetTempPath());

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.OutputNotWritable, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public void Output_through_a_link_to_the_dump_replaces_the_link_not_the_dump()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a symbolic link needs extra privileges on Windows.");
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string dump = Path.Combine(directory, "copy.dmp");
            File.Copy(CorpusDump(), dump);
            long size = new FileInfo(dump).Length;
            string link = Path.Combine(directory, "link.dmp");
            File.CreateSymbolicLink(link, dump);

            var (exitCode, _, _) = Run("analyze", dump, "--json", "-o", link);

            Assert.Equal(CliApp.Success, exitCode);
            Assert.Equal(size, new FileInfo(dump).Length);
            Assert.Null(new FileInfo(link).LinkTarget);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Cancelling_before_the_dump_is_open_is_reported()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = CliApp.Run(["analyze", CorpusDump(), "--json"], output, error, new CancellationToken(canceled: true));

        Assert.Equal(CliApp.Incomplete, exitCode);
        Assert.Equal(ErrorCode.Cancelled, JsonSerializer.Deserialize(output.ToString(), AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public void Info_writes_a_versioned_document()
    {
        var (exitCode, output, _) = Run("info", CorpusDump(), "--json");

        Assert.Equal(CliApp.Success, exitCode);
        DumpInfo info = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.DumpInfo)!;
        Assert.Equal(AnalysisReport.CurrentSchemaVersion, info.SchemaVersion);
        Assert.Single(info.Dump.Runtimes);
        Assert.Equal("DumpMiner.Corpus", info.Dump.EntryAssembly);
    }

    [Fact]
    public void Info_names_the_app()
    {
        var (exitCode, output, _) = Run("info", CorpusDump());

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains("App:           DumpMiner.Corpus", output, StringComparison.Ordinal);
        Assert.Equal(OperatingSystem.IsWindows(), output.Contains("Written:", StringComparison.Ordinal));
    }

    // The crash case has a finding, so these tests also cover the Markdown and JSON of a found problem.
    private static string CorpusDump()
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");
        return Path.Combine(root, "unhandled-exception.net11.0", "dump.dmp");
    }
}
