// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>threads</c> on real dumps from the generated corpus; skipped when there is none.</summary>
public sealed partial class ThreadsCommandTests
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
        // The thread table, then the groups. Titles are escaped, which MarkdownThreadWriterTests covers; signatures
        // are hex digits.
        Assert.Equal(
            ["## Thread table", .. report.Groups.Select(g => $"## {g.Title}")],
            markdown.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("## ", StringComparison.Ordinal)).Select(line => Unescaped().Replace(line, "$1")));
        Assert.All(report.ThreadList, t => Assert.Contains($"| 0x{t.OSThreadId:x} |", markdown, StringComparison.Ordinal));
        Assert.All(report.Groups, g => Assert.Contains($"Stack signature `{g.StackSignature}`.", markdown, StringComparison.Ordinal));
        Assert.Contains("   at System.Threading.Monitor", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("deadlock.net11.0")]
    [InlineData("sync-over-async.net10.0")]
    public void The_thread_table_has_a_row_for_each_thread_of_the_runtime_and_each_other_thread_of_the_dump(string corpusCase)
    {
        ThreadReport report = Threads(CorpusDump(corpusCase));

        // Each live thread of a group has its row, with the group's stack signature.
        ThreadDetails[] known = [.. report.ThreadList.Where(t => t.ManagedThreadId is not null)];
        Dictionary<int, ThreadDetails> rows = known.Where(t => t.IsAlive).ToDictionary(t => t.ManagedThreadId!.Value);
        Assert.All(report.Groups, g => Assert.All(g.Threads, t =>
            Assert.Equal((t.OSThreadId, g.StackSignature), (rows[t.ManagedThreadId].OSThreadId, rows[t.ManagedThreadId].StackSignature))));
        Assert.All(known, t => Assert.NotNull(t.Address));

        // A thread the runtime does not know has only what the dump tells of it, after the runtime's.
        ThreadDetails[] others = [.. report.ThreadList.SkipWhile(t => t.ManagedThreadId is not null)];
        Assert.NotEmpty(others);
        Assert.All(others, t => Assert.Equal((null, null, null, null, null), (t.ManagedThreadId, t.Address, t.State, t.StackSignature, t.CurrentException)));
        Assert.All(others, t => Assert.NotNull(t.DebuggerIndex));
        // No OS thread has two rows; an ended thread can have none.
        uint[] osThreads = [.. report.ThreadList.Select(t => t.OSThreadId).Where(id => id != 0)];
        Assert.Equal(osThreads.Length, osThreads.Distinct().Count());

        // Names are read on every runtime, the field's type known or not.
        Assert.Contains(known, t => t.Name is not null);

        // One main thread and one finalizer; the pool's workers are named and flagged as such.
        Assert.Single(report.ThreadList, t => t.Roles.Contains(ThreadRole.Main));
        Assert.Single(report.ThreadList, t => t.Roles.Contains(ThreadRole.Finalizer));
        Assert.All(report.ThreadList.Where(t => t.Name == ".NET TP Worker"), t => Assert.Equal([ThreadRole.ThreadPoolWorker], t.Roles));
        Assert.All(report.ThreadList.Where(t => t.Roles.Contains(ThreadRole.ThreadPoolWorker)), t => Assert.Contains(ThreadStateBit.ThreadPoolWorker, t.StateFlags!));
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

    // A character Markdown escapes, as the report writes it.
    [GeneratedRegex(@"\\(.)")]
    private static partial Regex Unescaped();
}
