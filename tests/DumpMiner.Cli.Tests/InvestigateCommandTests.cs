// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Tests.AI;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>investigate</c> on corpus dumps, against a local fake model server for the runs that ask a model.</summary>
public sealed class InvestigateCommandTests : IDisposable
{
    private const string Conclusion = """
        {"conclusion":{"kind":"diagnosed","problem":"deadlock","subjects":{"types":["DumpMiner.Corpus.Scenarios.Banking.Account"]},
          "text":"Threads 4 and 5 are deadlocked on DumpMiner.Corpus.Scenarios.Banking.Account locks.","citations":["F1"]},
         "alternatives":[],"statements":[],"nextCapture":[]}
        """;

    private readonly string _directory = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_missing_dump_fails_before_any_model_is_asked()
    {
        var (exitCode, output, _) = Run("investigate", Path.Combine(_directory, "missing.dmp"), "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.DumpNotFound, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("25")]
    public void The_budget_is_bounded(string maxToolCalls)
    {
        var (exitCode, output, _) = Run("investigate", Path.Combine(_directory, "missing.dmp"), "--max-tool-calls", maxToolCalls, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public void A_dry_run_makes_the_opening_calls_and_sends_no_path()
    {
        string dump = CliRunner.CorpusDump("deadlock.net11.0");

        var (exitCode, output, error) = Run("investigate", dump, "--dry-run", "--json", "--offline", "--symbol-cache", _directory);

        Assert.Equal(CliApp.Success, exitCode);
        Investigation investigation = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.Investigation)!;
        Assert.Equal(InvestigationStatus.NotSent, investigation.Status);
        Assert.Equal(["analyze_dump", "get_memory", "list_threads", "list_locks", "get_retained", "list_types"], investigation.Steps.Select(s => s.Tool));
        Assert.All(investigation.Steps, s => Assert.Null(s.Error));
        // The opening shows who holds each lock and who waits for it.
        Assert.Contains("O4 = list_locks {}\n{\"status\":\"complete\",\"waiting\":2,", investigation.Sent.Messages[^1].Text, StringComparison.Ordinal);
        Assert.Equal(VerdictKind.Diagnosed, investigation.RulesVerdict?.Kind);
        Assert.Equal("dump.dmp", investigation.Dump);
        string directory = Path.GetDirectoryName(dump)!;
        Assert.All(investigation.Sent.Messages, m => Assert.DoesNotContain(directory, m.Text, StringComparison.OrdinalIgnoreCase));
        Assert.All(investigation.Sent.Messages, m => Assert.DoesNotContain(directory.Replace(@"\", @"\\", StringComparison.Ordinal), m.Text, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("Investigating with", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Trace_sources_that_cannot_be_used_fail_before_the_dump_is_opened()
    {
        string dump = Path.Combine(_directory, "app.dmp");
        File.WriteAllBytes(dump, []);
        string sources = Path.Combine(_directory, "traces.json");
        File.WriteAllText(sources, """{"sources": {"apm": {"url": "https://apm.example/mcp", "calls": [{"tool": "get_trace", "arguments": {"id": "{threadId}"}}]}}}""");

        var (exitCode, output, _) = Run("investigate", dump, "--trace-sources", sources, "--dry-run", "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        ErrorDetail error = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error;
        Assert.Equal(ErrorCode.InvalidArguments, error.Code);
        Assert.Contains("{threadId}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void With_trace_sources_the_model_may_ask_about_a_trace_the_analysis_shows()
    {
        string dump = CliRunner.CorpusDump("parked-threads.net11.0");
        string sources = Path.Combine(_directory, "traces.json");
        File.WriteAllText(sources, """{"sources": {"apm": {"url": "https://apm.invalid/mcp", "calls": [{"tool": "get_trace", "arguments": {"trace_id": "{traceId}"}}]}}}""");

        var (exitCode, output, _) = Run("investigate", dump, "--trace-sources", sources, "--dry-run", "--json", "--offline", "--symbol-cache", _directory);

        Assert.Equal(CliApp.Success, exitCode);
        Investigation investigation = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.Investigation)!;
        Assert.Contains("- get_trace: Asks apm, the observability servers the user set up,", investigation.Sent.Messages[0].Text, StringComparison.Ordinal);
        Assert.Contains("\"tool\":\"get_trace\",\"arguments\":{\"source\":\"apm\",\"traceId\":\"", investigation.Sent.Messages[^1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain(investigation.Steps, s => s.Tool == "get_trace");
    }

    [Fact]
    public async Task A_conclusion_from_the_opening_is_checked_and_written_as_markdown()
    {
        string dump = CliRunner.CorpusDump("deadlock.net11.0");
        await using var server = await FakeModelServer.StartAsync(Conclusion);

        var (exitCode, output, error) = Run(
            "investigate", dump, "--max-tool-calls", "0", "--endpoint", server.Address.ToString(), "--model", "m", "--offline", "--symbol-cache", _directory);

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains("Investigating with m at", error, StringComparison.Ordinal);
        Assert.Contains("## The model's conclusion", output, StringComparison.Ordinal);
        Assert.Contains("Diagnosed: deadlock.", output, StringComparison.Ordinal);
        Assert.Contains("| O1 | analyze_dump | {} | opening |", output, StringComparison.Ordinal);
        Assert.Single(server.Requests);
    }

    // The tests never read the machine's environment, where a real API key or model could be set.
    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(args, output, error, _ => null, TestContext.Current.CancellationToken);
        return (exitCode, output.ToString(), error.ToString());
    }
}
