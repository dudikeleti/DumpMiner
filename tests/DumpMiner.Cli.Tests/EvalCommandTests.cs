// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Evaluation;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

public sealed class EvalCommandTests : IDisposable
{
    private const string NotADump = "not a dump";

    private readonly string _corpus = Directory.CreateTempSubdirectory("dumpminer-cli-eval-").FullName;

    public void Dispose() => Directory.Delete(_corpus, recursive: true);

    [Fact]
    public void Missing_corpus_is_reported()
    {
        var (exitCode, output, _) = Run("eval", Path.Combine(_corpus, "missing"), "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.CorpusNotFound, ErrorIn(output));
    }

    [Fact]
    public void Folder_without_labels_is_not_a_corpus()
    {
        var (exitCode, output, _) = Run("eval", _corpus, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.CorpusInvalid, ErrorIn(output));
    }

    [Fact]
    public void Malformed_labels_are_reported()
    {
        AddCase("idle.net11.0", labels: "{");

        var (exitCode, output, error) = Run("eval", _corpus, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.CorpusInvalid, ErrorIn(output));
        Assert.Contains(LabelledCorpus.LabelsFileName, error, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_rule_is_reported()
    {
        var (exitCode, output, _) = Run("eval", _corpus, "--rule", "DM0999", "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.UnknownRule, ErrorIn(output));
    }

    [Fact]
    public void A_dump_that_cannot_be_read_fails_only_its_case()
    {
        AddCase("idle.net11.0");

        var (exitCode, output, error) = Run("eval", _corpus, "--json");

        Assert.Equal(CliApp.Incomplete, exitCode);
        EvaluationReport report = ReportIn(output);
        Assert.Equal((1, 0, 1), (report.Corpus.Cases, report.Corpus.Analyzed, report.Corpus.Failed));
        CaseResult result = Assert.Single(report.Cases);
        Assert.Equal(AnalysisStatus.Failed, result.Status);
        Assert.NotNull(result.Error);
        Assert.Contains("[1/1] idle.net11.0", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Reports_are_written_to_the_output_files()
    {
        AddCase("idle.net11.0");
        string json = Path.Combine(_corpus, "evaluation.json");
        string markdown = Path.Combine(_corpus, "evaluation.md");

        var (exitCode, output, error) = Run("eval", _corpus, "--json", "--output", json, "--markdown-output", markdown);

        Assert.Equal(CliApp.Incomplete, exitCode);
        Assert.Empty(output);
        Assert.Equal("idle.net11.0", Assert.Single(ReportIn(File.ReadAllText(json)).Cases).Case);
        Assert.Contains("## Failed cases", File.ReadAllText(markdown), StringComparison.Ordinal);
        Assert.Contains("0 of 1 cases analysed.", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--output")]
    [InlineData("--markdown-output")]
    public void Output_cannot_be_written_into_a_case_folder(string option)
    {
        string dump = AddCase("idle.net11.0");

        var (exitCode, output, _) = Run("eval", _corpus, "--json", option, dump);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.OutputNotWritable, ErrorIn(output));
        Assert.Equal(NotADump, File.ReadAllText(dump));
    }

    [Fact]
    public void Output_and_markdown_output_must_be_different_files()
    {
        AddCase("idle.net11.0");
        string file = Path.Combine(_corpus, "evaluation");

        var (exitCode, output, _) = Run("eval", _corpus, "--json", "--output", file, "--markdown-output", file);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, ErrorIn(output));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Every_case_of_the_generated_corpus_is_analysed_and_scored()
    {
        string? root = Environment.GetEnvironmentVariable("DUMPMINER_CORPUS");
        Assert.SkipWhen(string.IsNullOrEmpty(root), "Set DUMPMINER_CORPUS to a folder created by 'DumpMiner.Corpus generate'.");

        // ClrMD rejects the genuine DAC of some .NET Framework 4.8 builds (see the corpus tests); this test is about scoring.
        var (exitCode, output, _) = Run("eval", root, "--json", "--no-verify-dac-signature");

        Assert.Equal(CliApp.Success, exitCode);
        EvaluationReport report = ReportIn(output);
        int cases = Directory.GetFiles(root, LabelledCorpus.LabelsFileName, SearchOption.AllDirectories).Length;
        Assert.Equal((cases, cases), (report.Corpus.Cases, report.Corpus.Analyzed));
        Counts dm0001 = Assert.Single(report.Rules, r => r.RuleId == "DM0001").Accuracy.Counts;
        Assert.Equal((0, 0), (dm0001.FalsePositives, dm0001.Failures));
    }

    private string AddCase(string id, string? labels = null)
    {
        string directory = Directory.CreateDirectory(Path.Combine(_corpus, id)).FullName;
        string dump = Path.Combine(directory, "dump.dmp");
        File.WriteAllText(dump, NotADump);
        File.WriteAllText(Path.Combine(directory, LabelledCorpus.LabelsFileName), labels ?? $$"""
            {
              "schemaVersion": 2,
              "case": "{{id}}",
              "scenario": { "name": "idle", "title": "t", "description": "d", "problem": "none" },
              "expected": [],
              "tolerated": [],
              "dump": { "file": "dump.dmp", "trigger": "live", "type": "heap", "os": "linux", "architecture": "x64" },
              "runtime": { "targetFramework": "net11.0", "version": "11.0.0" }
            }
            """);
        return dump;
    }

    private static ErrorCode ErrorIn(string output) => JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code;

    private static EvaluationReport ReportIn(string json) => JsonSerializer.Deserialize(json, EvaluationJsonContext.Default.EvaluationReport)!;
}
