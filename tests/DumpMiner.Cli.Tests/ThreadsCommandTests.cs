// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>threads</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed class ThreadsCommandTests
{
    [Fact]
    public void Every_live_thread_is_in_one_group_largest_first()
    {
        ThreadReport report = Threads(CorpusDump("deadlock.net11.0"));

        Assert.Equal((AnalysisReport.CurrentSchemaVersion, AnalysisStatus.Complete, null), (report.SchemaVersion, report.Status, report.ReasonCode));
        ThreadRef[] threads = [.. report.Groups.SelectMany(g => g.Threads)];
        Assert.Equal(report.Threads, threads.Length);
        Assert.Equal(threads.Length, threads.Select(t => t.ManagedThreadId).Distinct().Count());
        Assert.Equal(report.Groups.Count, report.Groups.Select(g => g.StackSignature).Distinct().Count());
        Assert.Equal(report.Groups.Select(g => g.Threads.Count).OrderDescending(), report.Groups.Select(g => g.Threads.Count));

        // The two threads of the deadlock wait with the same stack.
        Assert.Contains(report.Groups, g => g.Threads.Count == 2 && g.Frames.Any(f => f.Name.Contains("Monitor", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("deadlock.net11.0")]
    [InlineData("busy-lock.net11.0")]
    [InlineData("finalizer-lock-wait.net11.0")]
    [InlineData("threading-lock-deadlock.net11.0")]
    public void The_groups_are_those_the_analysis_cites(string corpusCase)
    {
        string dump = CorpusDump(corpusCase);
        ThreadReport report = Threads(dump);
        var (exitCode, json, error) = Run("analyze", dump, "--json");
        Assert.True(exitCode is CliApp.Success or CliApp.Incomplete, error);
        AnalysisReport analysis = JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.AnalysisReport)!;

        ThreadGroupEvidence[] cited = [.. analysis.Evidence.Values.OfType<ThreadGroupEvidence>()];
        Assert.NotEmpty(cited);
        Dictionary<string, string> groups = report.Groups.ToDictionary(g => g.StackSignature, Serialize);
        Assert.All(cited, group => Assert.Equal(groups[group.StackSignature], Serialize(group)));
    }

    [Fact]
    public void The_markdown_report_shows_each_group_with_its_stack()
    {
        string dump = CorpusDump("deadlock.net11.0");
        ThreadReport report = Threads(dump);

        var (exitCode, markdown, _) = Run("threads", dump);

        Assert.Equal(CliApp.Success, exitCode);
        Assert.StartsWith("# Threads of dump.dmp", markdown, StringComparison.Ordinal);
        Assert.Contains($"- Live managed threads: {report.Threads}, in {report.Groups.Count} groups with identical stacks", markdown, StringComparison.Ordinal);
        // Titles are escaped, which MarkdownThreadWriterTests covers; signatures are hex digits.
        Assert.Equal(report.Groups.Count, markdown.ReplaceLineEndings("\n").Split('\n').Count(line => line.StartsWith("## ", StringComparison.Ordinal)));
        Assert.All(report.Groups, g => Assert.Contains($"Stack signature `{g.StackSignature}`.", markdown, StringComparison.Ordinal));
        Assert.Contains("   at System.Threading.Monitor", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void The_dump_is_never_the_output()
    {
        string dump = CorpusDump("deadlock.net11.0");

        var (exitCode, json, _) = Run("threads", dump, "-o", dump, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.OutputNotWritable, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    private static ThreadReport Threads(string dump)
    {
        var (exitCode, json, error) = Run("threads", dump, "--json");
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ThreadReport)!;
    }

    private static string Serialize(ThreadGroupEvidence group) => JsonSerializer.Serialize<Evidence>(group, AnalysisJsonContext.Default.Evidence);

    private static string CorpusDump(string corpusCase)
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");
        return Path.Combine(root, corpusCase, "dump.dmp");
    }
}
