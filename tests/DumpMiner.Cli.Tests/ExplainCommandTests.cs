// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Tests.AI;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>explain</c> on a saved report against a local fake model server, and on a corpus dump when there is one.</summary>
public sealed class ExplainCommandTests : IDisposable
{
    private const string Answer = """
        {"statements":[
          {"kind":"fact","citations":["F1"],"text":"Threads 4 and 5 are deadlocked on two Shop.Account locks."},
          {"kind":"fact","citations":["E1"],"text":"Thread 9 also waits."}
        ]}
        """;

    private readonly string _directory = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task Saved_report_is_explained_and_checked()
    {
        await using var server = await FakeModelServer.StartAsync(Answer);

        var (exitCode, output, _) = Run("explain", Report(), "--endpoint", server.Address.ToString(), "--model", "m", "--json");

        Explanation explanation = Read(output);
        Assert.Equal(CliApp.Incomplete, exitCode);
        Assert.Equal(ExplanationStatus.Complete, explanation.Status);
        Assert.Equal([StatementStatus.Accepted, StatementStatus.Rejected], explanation.Statements.Select(s => s.Status));
        Assert.Equal(AnalysisStatus.Partial, explanation.Report.Status);
    }

    [Fact]
    public async Task Complete_report_with_a_complete_explanation_succeeds()
    {
        await using var server = await FakeModelServer.StartAsync(Answer);

        var (exitCode, output, error) = Run("explain", Report(AnalysisStatus.Complete), "--endpoint", server.Address.ToString(), "--model", "m", "--json");

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Equal(ExplanationStatus.Complete, Read(output).Status);
        Assert.Contains($"Asking m at {server.Address}", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Dry_run_for_a_hosted_model_needs_no_key()
    {
        var (_, output, _) = Run("explain", Report(), "--dry-run", "--provider", "openai", "--model", "m", "--json");

        Explanation explanation = Read(output);
        Assert.Equal(ExplanationStatus.NotSent, explanation.Status);
        Assert.Equal("https://api.openai.com/v1", explanation.Model.Endpoint);
        Assert.False(explanation.Model.IsLocal);
    }

    [Fact]
    public void Privacy_options_reach_the_request()
    {
        var (_, output, _) = Run("explain", Report(), "--dry-run", "--include-paths", "--include-exception-messages", "--json");

        Explanation explanation = Read(output);
        Assert.True(explanation.Request.IncludePaths);
        Assert.True(explanation.Request.IncludeExceptionMessages);
        Assert.Equal(0, explanation.Sent.WithheldExceptionMessages);
    }

    [Fact]
    public void Dump_options_are_accepted()
    {
        var (exitCode, output, _) = Run(
            "explain", Report(AnalysisStatus.Complete), "--dry-run", "--json", "--offline", "--symbol-cache", _directory, "--symbol-server", "https://symbols.example.com/");

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Equal(ExplanationStatus.NotSent, Read(output).Status);
    }

    [Fact]
    public void Errors_are_JSON_when_the_format_is_JSON()
    {
        string report = Report();

        var (missingExit, missing, _) = Run("explain", Path.Combine(_directory, "missing.json"), "--format", "json");
        var (sameExit, same, _) = Run("explain", report, "--output", report, "--format", "json");

        Assert.Equal(CliApp.UsageError, missingExit);
        Assert.Equal(ErrorCode.DumpNotFound, JsonSerializer.Deserialize(missing, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
        Assert.Equal(CliApp.UsageError, sameExit);
        Assert.Equal(ErrorCode.OutputNotWritable, JsonSerializer.Deserialize(same, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public async Task Markdown_keeps_rejected_statements_apart()
    {
        await using var server = await FakeModelServer.StartAsync(Answer);

        var (_, output, _) = Run("explain", Report(), "--endpoint", server.Address.ToString(), "--model", "m");

        int accepted = output.IndexOf("## What the evidence shows", StringComparison.Ordinal);
        int rejected = output.IndexOf("## Rejected statements", StringComparison.Ordinal);
        Assert.InRange(accepted, 0, rejected);
        Assert.True(output.IndexOf("Thread 9 also waits", StringComparison.Ordinal) > rejected);
        Assert.Contains("## What was sent", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Model_failure_still_writes_the_explanation()
    {
        await using var server = await FakeModelServer.StartAsync(Answer, status: 404);

        var (exitCode, output, error) = Run("explain", Report(), "--endpoint", server.Address.ToString(), "--model", "missing", "--json");

        Assert.Equal(CliApp.Incomplete, exitCode);
        Assert.Equal(ErrorCode.AIModelNotFound, Read(output).Error?.Code);
        Assert.Contains("ollama pull", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Dry_run_sends_nothing_and_shows_what_would_be_sent()
    {
        var (exitCode, output, _) = Run("explain", Report(), "--dry-run", "--endpoint", "http://127.0.0.1:9", "--json");

        Explanation explanation = Read(output);
        Assert.Equal(CliApp.Incomplete, exitCode);
        Assert.Equal(AnalysisStatus.Partial, explanation.Report.Status);
        Assert.Equal(ExplanationStatus.NotSent, explanation.Status);
        Assert.DoesNotContain("/dumps/shop.dmp", explanation.Sent.Messages[1].Text, StringComparison.Ordinal);
        Assert.Equal(2, explanation.Sent.WithheldExceptionMessages);
    }

    public static TheoryData<string[], ErrorCode> Refusals => new()
    {
        { ["--provider", "openai"], ErrorCode.AINotConfigured },
        { ["--endpoint", "http://models.example.com"], ErrorCode.InvalidArguments },
        { ["--finding", "F9"], ErrorCode.InvalidArguments },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Invalid_request_is_refused_before_anything_is_sent(string[] options, ErrorCode expected)
    {
        var (exitCode, output, _) = Run(["explain", Report(), "--json", .. options]);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(expected, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"schemaVersion":"9.9"}""")]
    public void File_that_is_not_a_report_of_this_version_is_refused(string json)
    {
        string path = Path.Combine(_directory, "other.json");
        File.WriteAllText(path, json);

        var (exitCode, output, _) = Run("explain", path, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.ReportUnreadable, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public void Corpus_dump_is_analysed_and_no_path_is_sent()
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");
        string dump = Path.Combine(root, "unhandled-exception.net11.0", "dump.dmp");

        var (exitCode, output, _) = Run("explain", dump, "--dry-run", "--json", "--offline", "--symbol-cache", _directory);

        Explanation explanation = Read(output);
        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains(explanation.Report.Findings, f => f.Problem == "unhandled-exception");
        Assert.All(explanation.Report.Findings, f => Assert.Contains(explanation.Sent.Messages, m => m.Text.Contains($"\"{f.Id}\"", StringComparison.Ordinal)));
        string directory = Path.GetDirectoryName(dump)!;
        Assert.All(explanation.Sent.Messages, m => Assert.DoesNotContain(directory, m.Text, StringComparison.OrdinalIgnoreCase));
        Assert.All(explanation.Sent.Messages, m => Assert.DoesNotContain(directory.Replace(@"\", @"\\", StringComparison.Ordinal), m.Text, StringComparison.OrdinalIgnoreCase));
    }

    private string Report(AnalysisStatus status = AnalysisStatus.Partial)
    {
        string path = Path.Combine(_directory, "report.json");
        File.WriteAllText(path, JsonSerializer.Serialize(SampleReport.Create() with { Status = status }, AnalysisJsonContext.Default.AnalysisReport));
        return path;
    }

    private static Explanation Read(string output) => JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.Explanation)!;

    // The tests never read the machine's environment, where a real API key or model could be set.
    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(args, output, error, _ => null, TestContext.Current.CancellationToken);
        return (exitCode, output.ToString(), error.ToString());
    }
}
