// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DumpMiner.AI;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>explain</c> command: a language model explains a report, and every statement is checked against its evidence.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateExplain(Option[] dumpOptions, Option<int> timeLimitOption, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var input = new Argument<FileInfo>("input") { Description = "A dump, or an analysis report written by dumpminer analyze --json." };
        var question = new Option<string?>("--question", "-q") { Description = "What to ask about the report. Default: explain the verdict and each finding." };
        var finding = new Option<string[]>("--finding") { Description = "Explain only this finding, such as F1; repeat the option for several." };
        ModelOptions modelOptions = CreateModelOptions();
        var includeExceptionMessages = new Option<bool>("--include-exception-messages")
        {
            Description = "Also send exception messages. They are text from the process's memory and can contain personal data or secrets.",
        };
        var includePaths = new Option<bool>("--include-paths")
        {
            Description = "Also send file paths found in the report's text, such as the missing file of a FileNotFoundException. They can contain user and machine names.",
        };
        var dryRun = new Option<bool>("--dry-run") { Description = "Show exactly what would be sent to the model, and send nothing." };
        var format = new Option<string>("--format")
        {
            Description = "Output format: markdown for people, json for programs (schema: dumpminer schema explanation).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the explanation to this file instead of standard output." };

        var command = new Command("explain", "Explain a dump's analysis with a language model. Each statement must cite the report's evidence, and statements the evidence does not support are shown as rejected.")
        {
            input,
            question,
            finding,
            modelOptions.Provider,
            modelOptions.Model,
            modelOptions.Endpoint,
            modelOptions.ApiKeyVariable,
            modelOptions.Timeout,
            includeExceptionMessages,
            includePaths,
            dryRun,
            format,
            json,
            output,
        };
        command.Options.Add(timeLimitOption);
        foreach (Option option in dumpOptions)
        {
            command.Options.Add(option);
        }

        command.SetAction((parse, _) => ExplainAsync(
            parse.GetRequiredValue(input),
            new ExplanationRequest
            {
                Question = parse.GetValue(question),
                FindingIds = [.. (parse.GetValue(finding) ?? []).Select(id => id.ToUpperInvariant())],
                IncludeExceptionMessages = parse.GetValue(includeExceptionMessages),
                IncludePaths = parse.GetValue(includePaths),
            },
            dryRun => modelOptions.Resolve(parse, _environment, dryRun),
            parse.GetValue(dryRun),
            parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
            parse.GetValue(output),
            new AnalysisOptions { Dump = openOptions(parse), TimeLimit = TimeLimit(parse.GetValue(timeLimitOption)) }));
        return new FormattedCommand(command, json, format);
    }

    private async Task<int> ExplainAsync(
        FileInfo input,
        ExplanationRequest request,
        Func<bool, ModelSettings> resolveSettings,
        bool dryRun,
        bool json,
        FileInfo? output,
        AnalysisOptions analysis)
    {
        if (!input.Exists)
        {
            return Fail(ErrorCode.DumpNotFound, $"Not found: {input.FullName}", null, json);
        }

        if (output is not null && IsInput(output, input, analysis.Dump))
        {
            return Fail(ErrorCode.OutputNotWritable, $"Refusing to overwrite {output.FullName}: it is an input.", "Choose another --output file.", json);
        }

        ModelSettings settings;
        try
        {
            settings = resolveSettings(dryRun);
        }
        catch (ModelConfigurationException ex)
        {
            return Fail(ex.Code, ex.Message, ex.Hint, json);
        }

        AnalysisReport? report;
        int failed;
        bool isReport;
        try
        {
            isReport = IsReport(input);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(ErrorCode.DumpUnreadable, $"Cannot read {input.FullName}: {ex.Message}", null, json);
        }

        if (isReport)
        {
            if (!TryReadReport(input, json, out report, out failed))
            {
                return failed;
            }
        }
        else if (CheckInputs(input, analysis.Dump, json) is { } inputError)
        {
            return inputError;
        }
        else if (!TryAnalyze(input, analysis, json, out report, out failed))
        {
            return failed;
        }

        if (request.FindingIds.FirstOrDefault(id => !report.Findings.Any(f => f.Id == id)) is { } unknown)
        {
            return Fail(ErrorCode.InvalidArguments, $"The report has no finding {unknown}.", "Run dumpminer analyze to see the findings.", json);
        }

        Explanation explanation;
        using (var connection = ModelConnection.Create(settings))
        {
            var explainer = new Explainer(connection);
            if (!dryRun)
            {
                ModelInfo model = connection.Model;
                _error.WriteLine($"Asking {model.Name} at {model.Endpoint}{(model.IsLocal ? " (this machine)" : "")}. This can take minutes.");
            }

            try
            {
                explanation = dryRun ? explainer.Prepare(report, request) : await explainer.ExplainAsync(report, request, _cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
            {
                return Fail(ErrorCode.Cancelled, "Cancelled while waiting for the model.", null, json, Incomplete);
            }
        }

        if (explanation.Error is { } error)
        {
            _error.WriteLine(error.Hint is null ? error.Message : $"{error.Message} {error.Hint}");
        }

        string text = json ? JsonSerializer.Serialize(explanation, Json.Explanation) : ToMarkdown(explanation, MarkdownExplanationWriter.Write);
        if (output is null)
        {
            _output.WriteLine(text);
        }
        else if (OutputFile.Write(output, text) is { } failure)
        {
            return Fail(ErrorCode.OutputNotWritable, $"Cannot write {output.FullName}: {failure}", null, json);
        }
        else
        {
            _error.WriteLine($"Explanation written to {output.FullName}.");
        }

        return explanation.Status != ExplanationStatus.Failed && report.Status == AnalysisStatus.Complete ? Success : Incomplete;
    }

    // A report is JSON; every dump format starts with a binary signature (MDMP, ELF, Mach-O).
    private static bool IsReport(FileInfo input)
    {
        using FileStream stream = input.OpenRead();
        Span<byte> start = stackalloc byte[64];
        int read = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        ReadOnlySpan<byte> text = start[..read];
        if (text.StartsWith(Encoding.UTF8.Preamble))
        {
            text = text[Encoding.UTF8.Preamble.Length..];
        }

        text = text.TrimStart(" \t\r\n"u8);
        return !text.IsEmpty && text[0] == (byte)'{';
    }

    private bool TryReadReport(FileInfo input, bool json, [NotNullWhen(true)] out AnalysisReport? report, out int exitCode)
    {
        report = null;
        exitCode = Success;
        try
        {
            using FileStream stream = input.OpenRead();
            report = JsonSerializer.Deserialize(stream, AnalysisJsonContext.Default.AnalysisReport);
        }
        catch (JsonException ex)
        {
            exitCode = Fail(ErrorCode.ReportUnreadable, $"{input.FullName} is not an analysis report of format {AnalysisReport.CurrentSchemaVersion}: {ex.Message}", "Write the report with dumpminer analyze --json, using this version.", json);
            return false;
        }

        if (report?.SchemaVersion != AnalysisReport.CurrentSchemaVersion)
        {
            exitCode = Fail(ErrorCode.ReportUnreadable, $"{input.FullName} has report format {report?.SchemaVersion ?? "(none)"}; this version reads {AnalysisReport.CurrentSchemaVersion}.", "Analyse the dump again with this version.", json);
            return false;
        }

        return true;
    }

    private static ModelOptions CreateModelOptions()
    {
        var provider = new Option<string?>("--provider")
        {
            Description = $"ollama (default; a model on this machine) or openai (the OpenAI API or any compatible service). Default from {ModelSettings.ProviderVariable}.",
        };
        provider.AcceptOnlyFromAmong("ollama", "openai");
        var model = new Option<string?>("--model")
        {
            Description = $"Model name. Default from {ModelSettings.ModelVariable}, else {ModelSettings.DefaultOllamaModel} for Ollama; required for openai.",
        };
        var endpoint = new Option<string?>("--endpoint")
        {
            Description = $"Base URL of the API, such as https://openrouter.ai/api/v1. HTTPS unless on this machine. Default from {ModelSettings.EndpointVariable}, else OLLAMA_HOST or the provider's own.",
        };
        var apiKeyVariable = new Option<string?>("--api-key-env")
        {
            Description = $"Environment variable that holds the API key. Default: {ModelSettings.DefaultApiKeyVariable}. Keys are never taken on the command line.",
        };
        var timeout = new Option<int?>("--model-timeout")
        {
            Description = $"Minutes to wait for each answer of the model, 1 to {ModelSettings.MostTimeoutMinutes}. Default from {ModelSettings.TimeoutVariable}, else 10. A model on a CPU can need more.",
        };
        return new ModelOptions(provider, model, endpoint, apiKeyVariable, timeout);
    }

    /// <summary>The options that choose a language model, shared by the commands that ask one.</summary>
    private sealed record ModelOptions(Option<string?> Provider, Option<string?> Model, Option<string?> Endpoint, Option<string?> ApiKeyVariable, Option<int?> Timeout)
    {
        /// <exception cref="ModelConfigurationException">The options or the environment do not describe a usable model.</exception>
        public ModelSettings Resolve(ParseResult parse, Func<string, string?> environment, bool dryRun) =>
            ModelSettings.Resolve(parse.GetValue(Provider), parse.GetValue(Model), parse.GetValue(Endpoint), parse.GetValue(ApiKeyVariable), environment, dryRun, parse.GetValue(Timeout));
    }
}
