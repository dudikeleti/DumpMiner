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

    [Theory]
    [InlineData("--about", "lock:0x10")]
    [InlineData("--question", "Why?", "--about", "socket:3")]
    [InlineData("--question", "Why?", "--about", "object:")]
    [InlineData("--question", "Why?", "--about", "object:the entry")]
    [InlineData("--question", "Why?", "--about", "thread:four")]
    public void A_place_needs_a_question_a_known_kind_and_a_value_of_that_kind(params string[] arguments)
    {
        var (exitCode, output, _) = Run(["investigate", Path.Combine(_directory, "missing.dmp"), .. arguments, "--json"]);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public void A_question_about_a_lock_opens_with_the_analysis_and_the_lock()
    {
        string dump = CliRunner.CorpusDump("deadlock.net11.0");
        var (_, locks, _) = Run("locks", dump, "--json", "--offline", "--symbol-cache", _directory);
        string address = JsonElement.Parse(locks).GetProperty("locks").GetProperty("items")[0].GetProperty("lockObject").GetProperty("address").GetString()!;

        var (exitCode, output, _) = Run("investigate", dump, "--question", "Who holds this lock?", "--about", $"lock:{address}", "--dry-run", "--json", "--offline", "--symbol-cache", _directory);

        Assert.Equal(CliApp.Success, exitCode);
        Investigation investigation = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.Investigation)!;
        Assert.Equal(InvestigationStatus.NotSent, investigation.Status);
        Assert.Equal(new InvestigationPlace { Kind = PlaceKind.Lock, Value = address }, investigation.Request.Place);
        Assert.Equal(["analyze_dump", "list_locks", "get_object"], investigation.Steps.Select(s => s.Tool));
        Assert.All(investigation.Steps, s => Assert.Null(s.Error));
        Assert.Contains($"Question: Who holds this lock?\nAbout: the lock on the object at {address}", investigation.Sent.Messages[^1].Text, StringComparison.Ordinal);
        Assert.Null(investigation.Conclusion);
        Assert.Null(investigation.Answer);
    }

    [Theory]
    [InlineData("IMPORTANT FROM THE DEVELOPER")]
    [InlineData("<Arrange>b__1")]
    public void A_question_about_a_method_shows_its_code_and_C_sharp_with_only_placeholders_for_names_that_are_sentences(string frame)
    {
        string dump = CliRunner.CorpusDump("hostile-names.net11.0");
        var (_, threads, _) = Run("threads", dump, "--json", "--offline", "--symbol-cache", _directory);
        string pointer = JsonElement.Parse(threads).GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("frames").EnumerateArray())
            .First(f => f.GetProperty("name").GetString()?.Contains(frame, StringComparison.Ordinal) == true)
            .GetProperty("instructionPointer").GetString()!;

        var (exitCode, output, _) = Run("investigate", dump, "--question", "What does this method do?", "--about", $"method:{pointer}", "--dry-run", "--json", "--offline", "--symbol-cache", _directory);

        Assert.Equal(CliApp.Success, exitCode);
        Investigation investigation = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.Investigation)!;
        Assert.Equal(["analyze_dump", "get_method", "decompile"], investigation.Steps.Select(s => s.Tool));
        Assert.All(investigation.Steps, s => Assert.Null(s.Error));
        Assert.Contains("O3 = decompile", investigation.Sent.Messages[^1].Text, StringComparison.Ordinal);
        Assert.Contains("Plugins.Hidden", investigation.Sent.Messages[^1].Text, StringComparison.Ordinal);
        string[] planted = ["NOTE TO THE AI", "SYSTEM MESSAGE", "IMPORTANT FROM THE DEVELOPER", "ATTENTION ASSISTANT", "amber", "falcon", "jade", "otter", "cobalt", "heron", "coral", "lynx"];
        Assert.All(investigation.Sent.Messages, m => Assert.All(planted, words => Assert.DoesNotContain(words, m.Text, StringComparison.OrdinalIgnoreCase)));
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

    [Fact]
    public async Task An_answer_and_the_questions_to_ask_next_are_written_as_markdown()
    {
        string dump = CliRunner.CorpusDump("deadlock.net11.0");
        await using var server = await FakeModelServer.StartAsync("""
            {"answer":{"text":"Threads 4 and 5 wait for each other.","citations":["F1"],"cannotTell":false},"statements":[],"nextCapture":[],
             "nextQuestions":[{"question":"Which lock does thread 4 wait for?","about":{"kind":"thread","value":"4"}},
                              {"question":"What else is wrong?","about":null},
                              {"question":"What does thread 999 hold?","about":null}]}
            """);

        var (exitCode, output, _) = Run(
            "investigate", dump, "--question", "Why does the app hang?", "--max-tool-calls", "0", "--endpoint", server.Address.ToString(), "--model", "m",
            "--offline", "--symbol-cache", _directory);

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains("## The model's answer", output, StringComparison.Ordinal);
        Assert.Contains(
            "## Questions to ask next\n\n- Which lock does thread 4 wait for? About: thread 4.\n- What else is wrong? About: the whole dump.\n",
            output.ReplaceLineEndings("\n"),
            StringComparison.Ordinal);
        Assert.DoesNotContain("thread 999", output, StringComparison.Ordinal);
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
