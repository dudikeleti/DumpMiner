// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Dumps;
using DumpMiner.Evaluation;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

public sealed class CliAppTests
{
    [Fact]
    public void Missing_command_is_a_usage_error()
    {
        var (exitCode, _, _) = Run();

        Assert.Equal(CliApp.UsageError, exitCode);
    }

    [Fact]
    public void Unknown_option_is_a_usage_error()
    {
        var (exitCode, _, _) = Run("info", "x.dmp", "--bogus");

        Assert.Equal(CliApp.UsageError, exitCode);
    }

    [Fact]
    public void Missing_dump_is_reported()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".dmp");

        var (exitCode, _, error) = Run("info", path);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Contains("Dump not found", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_folder_named_as_the_dump_is_said_to_be_a_folder()
    {
        string folder = Directory.CreateTempSubdirectory("dumpminer-cli-").FullName;
        try
        {
            var (exitCode, _, error) = Run("analyze", folder);

            Assert.Equal(CliApp.UsageError, exitCode);
            Assert.Contains($"This is a folder, not a dump: {folder}", error, StringComparison.Ordinal);
            Assert.Contains("Name a dump file in it.", error, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder);
        }
    }

    [Fact]
    public void Missing_dac_is_reported()
    {
        string dump = Path.GetTempFileName();
        try
        {
            var (exitCode, _, error) = Run("info", dump, "--dac", dump + ".missing");

            Assert.Equal(CliApp.UsageError, exitCode);
            Assert.Contains("DAC not found", error, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(dump);
        }
    }

    [Theory]
    [InlineData("info")]
    [InlineData("analyze")]
    [InlineData("threads")]
    [InlineData("eval")]
    [InlineData("reproduce")]
    [InlineData("mcp")]
    public void A_program_folder_that_is_no_folder_is_a_usage_error_in_every_command(string command)
    {
        string file = Path.GetTempFileName();
        try
        {
            string[] target = command == "mcp" ? [] : [file];
            var missing = Run([command, .. target, "--program", file + ".missing"]);
            var notAFolder = Run([command, .. target, "--program", file]);

            Assert.Equal((CliApp.UsageError, CliApp.UsageError), (missing.ExitCode, notAFolder.ExitCode));
            Assert.Contains($"--program: There is no folder {file}.missing.", missing.Error, StringComparison.Ordinal);
            Assert.Contains($"--program: {file} is a file, not the folder with the program's files.", notAFolder.Error, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("not a dump")]
    [InlineData("")]
    public void File_that_is_not_a_dump_is_reported(string content)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, content);

            var (exitCode, _, error) = Run("info", path);

            Assert.Equal(CliApp.UsageError, exitCode);
            Assert.Contains("Cannot read", error, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("info", "symbols.example.com", "not an absolute URI")]
    [InlineData("info", "http://symbols.example.com/", "HTTPS")]
    [InlineData("analyze", "http://symbols.example.com/", "HTTPS")]
    public void Unusable_symbol_server_is_a_usage_error(string command, string server, string reason)
    {
        var (exitCode, _, error) = Run(command, "x.dmp", "--symbol-server", server);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Contains(reason, error, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_names_of_dac_results_and_errors_are_stable()
    {
        RuntimeSummary runtime = new(
            RuntimeKind.Core, null, null, "/rt/libcoreclr.so", new DacCandidate("/cache/libmscordaccore.so", DacSource.SymbolCache, DacVerification.SameVersionAndCommit),
            [], null, null, null, null, null, "error", RuntimeOpenError.DacUnavailableOffline);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(new DumpSummary("d.dmp", DumpOS.Linux, "X64", [runtime]), AnalysisJsonContext.Default.DumpSummary));
        var written = json.RootElement.GetProperty("runtimes")[0];

        Assert.Equal("symbol-cache", written.GetProperty("dac").GetProperty("source").GetString());
        Assert.Equal("same-version-and-commit", written.GetProperty("dac").GetProperty("verification").GetString());
        Assert.Equal("dac-unavailable-offline", written.GetProperty("errorCode").GetString());
    }

    [Fact]
    public void Help_lists_the_commands()
    {
        var (exitCode, output, _) = Run("--help");

        Assert.Equal(CliApp.Success, exitCode);
        Assert.All(["analyze", "eval", "info", "modules", "rules", "schema", "threads", "locks", "types", "handles", "finalizer", "segments", "exceptions"], command => Assert.Contains(command, output, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ErrorCode.DumpNotFound, "analyze", "missing.dmp", "--json")]
    [InlineData(ErrorCode.DumpNotFound, "analyze", "missing.dmp", "--format", "sarif")]
    [InlineData(ErrorCode.DumpNotFound, "info", "missing.dmp", "--json")]
    [InlineData(ErrorCode.DumpNotFound, "modules", "missing.dmp", "--json")]
    [InlineData(ErrorCode.DumpNotFound, "threads", "missing.dmp", "--format", "json")]
    [InlineData(ErrorCode.InvalidArguments, "threads", "missing.dmp", "--json", "--bogus")]
    [InlineData(ErrorCode.DumpNotFound, "locks", "missing.dmp", "--json")]
    [InlineData(ErrorCode.DumpNotFound, "types", "missing.dmp", "--json")]
    [InlineData(ErrorCode.DumpNotFound, "handles", "missing.dmp", "--json")]
    [InlineData(ErrorCode.DumpNotFound, "finalizer", "missing.dmp", "--json")]
    [InlineData(ErrorCode.DumpNotFound, "segments", "missing.dmp", "--json")]
    [InlineData(ErrorCode.DumpNotFound, "exceptions", "missing.dmp", "--json")]
    [InlineData(ErrorCode.UnknownRule, "analyze", "--rule", "DM0001", "--rule", "dm0999", "missing.dmp", "--json")]
    [InlineData(ErrorCode.InvalidArguments, "analyze", "missing.dmp", "--json", "--bogus")]
    [InlineData(ErrorCode.InvalidArguments, "rules", "--json", "--bogus")]
    [InlineData(ErrorCode.InvalidArguments, "analyze", "--format", "json")]
    public void With_json_output_an_error_is_json_too(ErrorCode code, params string[] args)
    {
        var (exitCode, output, error) = Run(args);

        Assert.Equal(CliApp.UsageError, exitCode);
        ErrorReport report = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!;
        Assert.Equal((AnalysisReport.CurrentSchemaVersion, code), (report.SchemaVersion, report.Error.Code));
        Assert.Contains(report.Error.Message, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("analyze", "missing.dmp")]
    [InlineData("analyze")]
    [InlineData("analyze", "missing.dmp", "--bogus")]
    [InlineData("analyze", "missing.dmp", "--format", "markdown", "--bogus")]
    [InlineData("info", "missing.dmp", "--bogus")]
    [InlineData("threads", "missing.dmp")]
    [InlineData("rules", "--bogus")]
    public void Without_json_output_an_error_goes_only_to_standard_error(params string[] args)
    {
        var (exitCode, output, error) = Run(args);

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Empty(output);
        Assert.NotEmpty(error);
    }

    [Fact]
    public void Every_unknown_rule_is_named_in_argument_order()
    {
        var (exitCode, output, _) = Run("analyze", "missing.dmp", "--rule", "dm0999", "--rule", "DM0001", "--rule", "DM0998", "--rule", "DM0999", "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal("There are no rules DM0999, DM0998.", JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Message);
    }

    [Fact]
    public void Rule_option_does_not_take_the_dump_path()
    {
        var (_, output, _) = Run("analyze", "--rule", "DM0001", "missing.dmp", "--json");

        Assert.Equal(ErrorCode.DumpNotFound, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    [Fact]
    public void Missing_dac_is_reported_as_json()
    {
        string dump = Path.GetTempFileName();
        try
        {
            var (exitCode, output, _) = Run("analyze", dump, "--dac", dump + ".missing", "--json");

            Assert.Equal(CliApp.UsageError, exitCode);
            Assert.Equal(ErrorCode.DacNotFound, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
        }
        finally
        {
            File.Delete(dump);
        }
    }

    [Fact]
    public void Output_cannot_overwrite_the_dump()
    {
        string dump = Path.GetTempFileName();
        try
        {
            File.WriteAllText(dump, "the dump");

            var (exitCode, output, _) = Run("analyze", dump, "--output", dump, "--json");

            Assert.Equal(CliApp.UsageError, exitCode);
            Assert.Equal(ErrorCode.OutputNotWritable, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
            Assert.Equal("the dump", File.ReadAllText(dump));
        }
        finally
        {
            File.Delete(dump);
        }
    }

    [Fact]
    public void The_mcp_server_does_not_start_with_a_files_folder_it_cannot_use()
    {
        string file = Path.GetTempFileName();
        try
        {
            var (exitCode, output, error) = Run("mcp", "--write-files-to", file);

            Assert.Equal(CliApp.UsageError, exitCode);
            Assert.Empty(output);
            Assert.StartsWith($"Cannot write files into {file}", error, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Modules_are_extracted_only_into_a_new_or_empty_folder()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("dumpminer-cli-");
        string dump = Path.Combine(folder.FullName, "app.dmp");
        try
        {
            File.WriteAllText(dump, "the dump");

            var (exitCode, output, _) = Run("modules", dump, "--extract", folder.FullName, "--json");

            Assert.Equal(CliApp.UsageError, exitCode);
            Assert.Equal(ErrorCode.OutputNotWritable, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
            Assert.Equal("the dump", File.ReadAllText(dump));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Unreadable_dump_is_reported_for_analysis()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "not a dump");

            var (exitCode, output, _) = Run("analyze", path, "--json");

            Assert.Equal(CliApp.UsageError, exitCode);
            Assert.Equal(ErrorCode.DumpUnreadable, JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Unexpected_failure_is_an_internal_error()
    {
        using var error = new StringWriter();

        int exitCode = CliApp.Run(["rules"], new FailingWriter(), error, TestContext.Current.CancellationToken);

        Assert.Equal(CliApp.InternalError, exitCode);
        Assert.Contains("DumpMiner failed unexpectedly: IOException: The pipe is closed.", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_format_is_a_usage_error()
    {
        var (exitCode, _, _) = Run("analyze", "x.dmp", "--format", "html");

        Assert.Equal(CliApp.UsageError, exitCode);
    }

    [Fact]
    public void Rules_lists_the_built_in_rules_as_json()
    {
        var (exitCode, output, _) = Run("rules", "--json");

        Assert.Equal(CliApp.Success, exitCode);
        RuleCatalog catalog = JsonSerializer.Deserialize(output, AnalysisJsonContext.Default.RuleCatalog)!;
        RuleInfo rule = Assert.Single(catalog.Rules, r => r.Id == "DM0001");
        Assert.Equal(("exception-in-flight", RuleCost.Stacks), (rule.Problem, rule.Cost));
    }

    [Fact]
    public void Rules_lists_the_built_in_rules_as_text()
    {
        var (exitCode, output, _) = Run("rules");

        Assert.Equal(CliApp.Success, exitCode);
        Assert.Contains("DM0001  Exception in flight (exception-in-flight, cost: stacks)", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData]
    [InlineData("analysis-report")]
    [InlineData("rule-catalog")]
    [InlineData("dump-info")]
    [InlineData("error-report")]
    [InlineData("module-report")]
    [InlineData("evaluation-report")]
    [InlineData("investigation-evaluation")]
    public void Schema_writes_the_embedded_schema(params string[] name)
    {
        var (exitCode, output, _) = Run(["schema", .. name]);

        Assert.Equal(CliApp.Success, exitCode);
        PublishedSchema[] schemas = [.. PublishedSchema.All, EvaluationReport.Schema, InvestigationEvaluation.Schema];
        using var reader = new StreamReader(schemas.Single(s => s.Name == (name.Length == 0 ? "analysis-report" : name[0])).Open());
        Assert.Equal(reader.ReadToEnd(), output);
    }

    private sealed class FailingWriter : StringWriter
    {
        public override void WriteLine(string? value) => throw new IOException("The pipe is closed.");
    }
}
