// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Evaluation;
using DumpMiner.Tests.AI;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>eval-investigate</c> on corpus cases against a local fake model server.</summary>
public sealed class EvalInvestigateCommandTests : IDisposable
{
    // The model sees the corpus's names neutralised: Shop.Banking.Account is DumpMiner.Corpus.Scenarios.Banking.Account.
    private const string Diagnosis = """
        {"conclusion":{"kind":"diagnosed","problem":"deadlock","subjects":[{"kind":"type","id":"Shop.Banking.Account"}],
          "text":"Threads 4 and 5 are deadlocked on Shop.Banking.Account locks.","citations":["F1"]},
         "alternatives":[],"statements":[],"nextCapture":[]}
        """;

    private const string NoProblem = """
        {"conclusion":{"kind":"no-problem-found","problem":null,"subjects":[],"text":"Nothing is wrong.","citations":["O1"]},
         "alternatives":[],"statements":[],"nextCapture":[]}
        """;

    private readonly string _directory = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData]
    [InlineData("corpus", "--combine", "a.json")]
    public void Either_a_corpus_or_reports_to_combine_is_needed(params string[] args)
    {
        var (exitCode, output, _) = Run(["eval-investigate", .. args, "--json"]);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public void An_unknown_case_is_refused_before_any_model_is_asked()
    {
        string corpus = Corpus();

        var (exitCode, output, _) = Run("eval-investigate", corpus, "--case", "no-such-case", "--json", "--model", "m");

        Assert.Equal(CliApp.UsageError, exitCode);
        ErrorReport error = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!;
        Assert.Equal(ErrorCode.InvalidArguments, error.Error.Code);
        Assert.Contains("no-such-case", error.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_model_sees_neutral_names_and_its_diagnosis_is_scored_with_the_corpus_names()
    {
        string corpus = Corpus();
        await using var server = await FakeModelServer.StartAsync(Diagnosis);
        string investigations = Path.Combine(_directory, "investigations");

        var (exitCode, output, error) = Run(
            "eval-investigate", corpus, "--case", "deadlock.net11.0", "--max-tool-calls", "0", "--json", "--investigations", investigations,
            "--endpoint", server.Address.ToString(), "--model", "m", "--offline", "--symbol-cache", _directory);

        Assert.True(exitCode == CliApp.Success, error);
        InvestigationEvaluation report = JsonSerializer.Deserialize(output, EvaluationJsonContext.Default.InvestigationEvaluation)!;
        InvestigationCaseResult result = Assert.Single(report.Cases);
        Assert.Equal(InvestigationOutcome.Diagnosed, result.Outcome);
        Assert.Equal(Subject.Type("DumpMiner.Corpus.Scenarios.Banking.Account"), Assert.Single(result.Subjects));
        Assert.Empty(result.HeldOutRules);
        Assert.Equal(new Ratio(1, 1), report.Scores.Diagnosed);
        Assert.Contains("[1/1] deadlock.net11.0: diagnosed (deadlock), 0 calls", error, StringComparison.Ordinal);

        string sent = Sent(server);
        string deadlockRule = AnalysisRunner.CreateDefault().Rules.Single(r => r.Problem == "deadlock").Id;
        Assert.Contains($"\"ruleId\":\"{deadlockRule}\"", sent, StringComparison.Ordinal);
        Assert.Contains("Shop.Banking.Account", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("DumpMiner.Corpus", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("DeadlockScenario", sent, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(investigations, "deadlock.net11.0.json")));
    }

    [Fact]
    public async Task Held_out_rules_neither_run_nor_show_and_reports_of_parts_combine()
    {
        string corpus = Corpus();
        string deadlockRule = AnalysisRunner.CreateDefault().Rules.Single(r => r.Problem == "deadlock").Id;
        await using var server = await FakeModelServer.StartAsync(NoProblem);
        string[] model = ["--held-out", "--max-tool-calls", "0", "--json", "--endpoint", server.Address.ToString(), "--model", "m", "--offline", "--symbol-cache", _directory];
        string trap = Path.Combine(_directory, "trap.json");
        string idle = Path.Combine(_directory, "idle.json");

        var (trapExit, _, trapError) = Run(["eval-investigate", corpus, "--case", "busy-lock.net11.0", "--output", trap, .. model]);
        string sent = Sent(server);
        var (idleExit, _, idleError) = Run(["eval-investigate", corpus, "--case", "idle.net11.0", "--output", idle, .. model]);
        var (exitCode, output, error) = Run("eval-investigate", "--combine", trap, idle, "--json");

        Assert.True(trapExit == CliApp.Success, trapError);
        Assert.True(idleExit == CliApp.Success, idleError);
        Assert.True(exitCode == CliApp.Success, error);
        Assert.DoesNotContain($"\"ruleId\":\"{deadlockRule}\"", sent, StringComparison.Ordinal);
        InvestigationEvaluation report = JsonSerializer.Deserialize(output, EvaluationJsonContext.Default.InvestigationEvaluation)!;
        Assert.Equal(["busy-lock.net11.0", "idle.net11.0"], report.Cases.Select(c => c.Case));
        Assert.Equal([deadlockRule], report.Cases[0].HeldOutRules);
        Assert.Empty(report.Cases[1].HeldOutRules);
        Assert.All(report.Cases, c => Assert.Equal(InvestigationOutcome.NoProblemFound, c.Outcome));
        Assert.Equal(new Ratio(0, 2), report.Scores.Overclaim);
        Assert.True(report.Condition.RulesHeldOut);
    }

    [Fact]
    public async Task Reports_of_different_conditions_do_not_combine()
    {
        string corpus = Corpus();
        await using var server = await FakeModelServer.StartAsync(NoProblem);
        string heldOut = Path.Combine(_directory, "held-out.json");
        string allRules = Path.Combine(_directory, "all-rules.json");
        string[] model = ["--case", "idle.net11.0", "--max-tool-calls", "0", "--json", "--endpoint", server.Address.ToString(), "--model", "m", "--offline", "--symbol-cache", _directory];

        Run(["eval-investigate", corpus, "--held-out", "--output", heldOut, .. model]);
        Run(["eval-investigate", corpus, "--output", allRules, .. model]);
        var (exitCode, output, _) = Run("eval-investigate", "--combine", heldOut, allRules, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    // What the model read: the text of every message of every request.
    private static string Sent(FakeModelServer server) => string.Join(
        "\n",
        server.Requests.SelectMany(r => r.Body["messages"]!.AsArray()).Select(m => m!["content"]!.GetValue<string>()));

    private static string Corpus() => Path.GetDirectoryName(CliRunner.CorpusDump("idle.net11.0"))! is var folder ? Path.GetDirectoryName(folder)! : "";

    // The tests never read the machine's environment, where a real API key or model could be set.
    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = CliApp.Run(args, output, error, _ => null, TestContext.Current.CancellationToken);
        return (exitCode, output.ToString(), error.ToString());
    }
}
