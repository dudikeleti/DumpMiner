// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using DumpMiner.AI;
using DumpMiner.Analysis;
using DumpMiner.Engine;
using DumpMiner.Evaluation;
using DumpMiner.Mcp;

namespace DumpMiner.Cli;

/// <summary>
/// The <c>eval-investigate</c> command: a language model investigates every dump of a labelled corpus, as
/// <c>investigate</c> does, and its conclusions are scored against the labels.
/// </summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateEvalInvestigate(
        Option<FileInfo?> output,
        Option<FileInfo?> markdownOutput,
        Option<bool> noVerifyOption,
        Option<Uri[]> symbolServerOption,
        Option<DirectoryInfo?> symbolCacheOption,
        Option<bool> offlineOption,
        Option<DirectoryInfo?> programOption)
    {
        var corpus = new Argument<DirectoryInfo?>("corpus")
        {
            Description = "Folder of a labelled dump corpus, such as the corpus generator writes.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var heldOut = new Option<bool>("--held-out")
        {
            Description = "Hold out the rules of each case's problem, and for a trap the rules it tests: they do not run and their outcome is not shown, so the model must find the problem, or that there is none, with the other tools.",
        };
        var maxToolCalls = new Option<int>("--max-tool-calls")
        {
            Description = $"Most tool calls the model may ask for in each case after the {IInvestigationTools.OpeningCalls.Count} opening calls; 0 measures a conclusion from those alone.",
            DefaultValueFactory = _ => Investigator.DefaultMaxToolCalls,
        };
        maxToolCalls.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() is < 0 or > Investigator.MostToolCalls)
            {
                result.AddError($"--max-tool-calls must be from 0 to {Investigator.MostToolCalls}.");
            }
        });
        var caseIds = new Option<string[]>("--case") { Description = "Only this case, by ID; repeat the option for several." };
        var combine = new Option<FileInfo[]>("--combine")
        {
            Description = "Instead of investigating, combine these JSON reports of parts of a corpus, run with one model under one condition.",
            AllowMultipleArgumentsPerToken = true,
        };
        var investigations = new Option<DirectoryInfo?>("--investigations")
        {
            Description = "Also write each case's investigation, with what was sent to the model, to <case>.json in this folder.",
        };
        ModelOptions modelOptions = CreateModelOptions();
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema investigation-evaluation).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };

        var command = new Command(
            "eval-investigate",
            "Measure how well a language model investigates the dumps of a labelled corpus with DumpMiner's tools: how often it diagnoses the labelled problem and subject, and how often it diagnoses a problem that is not there.")
        {
            corpus,
            heldOut,
            maxToolCalls,
            caseIds,
            modelOptions.Provider,
            modelOptions.Model,
            modelOptions.Endpoint,
            modelOptions.ApiKeyVariable,
            modelOptions.Timeout,
            investigations,
            combine,
            format,
            json,
            output,
            markdownOutput,
            noVerifyOption,
            symbolServerOption,
            symbolCacheOption,
            offlineOption,
            programOption,
        };
        command.SetAction((parse, _) =>
        {
            bool asJson = parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat;
            var outputs = new EvaluationOutputs(asJson, parse.GetValue(output), parse.GetValue(markdownOutput));
            FileInfo[] reports = parse.GetValue(combine) ?? [];
            DirectoryInfo? folder = parse.GetValue(corpus);
            if ((folder is null) == (reports.Length == 0))
            {
                return Task.FromResult(Fail(ErrorCode.InvalidArguments, "Give either a corpus folder or --combine with reports, not both.", "Run the command with --help to see its usage.", asJson));
            }

            if (folder is null)
            {
                return Task.FromResult(CombineInvestigationReports(reports, outputs));
            }

            var settings = new McpServerSettings
            {
                Engine = CurrentEngine(),
                Log = TextWriter.Synchronized(_error).WriteLine,
                MaxOpenDumps = 1,
                VerifyDacSignature = !parse.GetValue(noVerifyOption),
                SymbolServers = parse.GetValue(symbolServerOption) is { Length: > 0 } servers ? servers : null,
                SymbolCache = parse.GetValue(symbolCacheOption)?.FullName,
                Offline = parse.GetValue(offlineOption),
                ProgramFolder = parse.GetValue(programOption)?.FullName,
            };
            return EvalInvestigateAsync(
                folder,
                new InvestigationCondition { RulesHeldOut = parse.GetValue(heldOut), MaxToolCalls = parse.GetValue(maxToolCalls) },
                parse.GetValue(caseIds) ?? [],
                settings,
                () => modelOptions.Resolve(parse, _environment, dryRun: false),
                parse.GetValue(investigations),
                outputs);
        });
        return new FormattedCommand(command, json, format);
    }

    private async Task<int> EvalInvestigateAsync(
        DirectoryInfo corpus,
        InvestigationCondition condition,
        string[] caseIds,
        McpServerSettings tools,
        Func<ModelSettings> resolveSettings,
        DirectoryInfo? investigations,
        EvaluationOutputs outputs)
    {
        bool json = outputs.Json;
        if (!corpus.Exists)
        {
            return Fail(ErrorCode.CorpusNotFound, $"Corpus not found: {corpus.FullName}", null, json);
        }

        IReadOnlyList<CorpusCase> cases;
        try
        {
            cases = LabelledCorpus.Read(corpus.FullName);
        }
        catch (Exception ex) when (ex is CorpusFormatException or IOException or UnauthorizedAccessException)
        {
            return Fail(ErrorCode.CorpusInvalid, ex.Message, null, json);
        }

        if (caseIds.Except(cases.Select(c => c.Labels.Case), StringComparer.Ordinal).ToList() is { Count: > 0 } unknown)
        {
            return Fail(ErrorCode.InvalidArguments, $"The corpus has no case {string.Join(", ", unknown)}.", null, json);
        }

        cases = caseIds.Length == 0 ? cases : [.. cases.Where(c => caseIds.Contains(c.Labels.Case, StringComparer.Ordinal))];
        if (cases.Count == 0)
        {
            return Fail(ErrorCode.CorpusInvalid, $"There is no {LabelledCorpus.LabelsFileName} below {corpus.FullName}.", "Generate a corpus as corpus/README.md describes.", json);
        }

        if (RefuseOutputs(outputs, cases, investigations) is { } refused)
        {
            return refused;
        }

        ModelSettings settings;
        try
        {
            settings = resolveSettings();
        }
        catch (ModelConfigurationException ex)
        {
            return Fail(ex.Code, ex.Message, ex.Hint, json);
        }

        try
        {
            investigations?.Create();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(ErrorCode.OutputNotWritable, $"Cannot create {investigations!.FullName}: {ex.Message}", null, json);
        }

        using var connection = ModelConnection.Create(settings);
        var investigator = new Investigator(connection, _runner.Rules);
        var request = new InvestigationRequest { MaxToolCalls = condition.MaxToolCalls, IncludePaths = false, IncludeExceptionMessages = false, IncludeObjectContents = false };
        _error.WriteLine($"Investigating {cases.Count} cases with {connection.Model.Name} at {connection.Model.Endpoint}. Each can take many minutes.");
        int done = 0;
        InvestigationEvaluation report;
        try
        {
            report = await InvestigationEvaluator.EvaluateAsync(
                cases,
                condition,
                [.. _runner.Rules],
                async (corpusCase, heldOut, names, cancellationToken) =>
                {
                    await using InvestigationToolHost host = await InvestigationToolHost.OpenAsync(corpusCase.DumpPath, tools, condition.RulesHeldOut ? heldOut : null, cancellationToken: cancellationToken).ConfigureAwait(false);
                    Investigation investigation = await investigator.InvestigateAsync(new NeutralNameTools(host, names), request, cancellationToken).ConfigureAwait(false);
                    if (investigations is not null)
                    {
                        File.WriteAllText(Path.Combine(investigations.FullName, $"{corpusCase.Labels.Case}.json"), JsonSerializer.Serialize(investigation, Json.Investigation) + Environment.NewLine);
                    }

                    return investigation;
                },
                ToolInfo.Current,
                connection.Model,
                new CaseProgress(result => _error.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{++done}/{cases.Count}] {result.Case}: {Describe(result)}"))),
                _cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
            return Fail(ErrorCode.Cancelled, "Cancelled before every case was investigated.", null, json, Incomplete);
        }

        _error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{report.Corpus.Cases - report.Corpus.Failed} of {report.Corpus.Cases} cases investigated."));
        return WriteInvestigationEvaluation(outputs, report);
    }

    private int CombineInvestigationReports(FileInfo[] files, EvaluationOutputs outputs)
    {
        var parts = new List<InvestigationEvaluation>(files.Length);
        foreach (FileInfo file in files)
        {
            try
            {
                using FileStream stream = file.OpenRead();
                parts.Add(JsonSerializer.Deserialize(stream, EvaluationJsonContext.Default.InvestigationEvaluation)
                    ?? throw new JsonException("The report is null."));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return Fail(ErrorCode.ReportUnreadable, $"Cannot read {file.FullName}: {ex.Message}", "Combine reports that eval-investigate wrote with --json.", outputs.Json);
            }
        }

        InvestigationEvaluation report;
        try
        {
            report = InvestigationEvaluator.Combine(parts);
        }
        catch (ArgumentException ex)
        {
            return Fail(ErrorCode.InvalidArguments, ex.Message, null, outputs.Json);
        }

        return WriteInvestigationEvaluation(outputs, report);
    }

    private static string Describe(InvestigationCaseResult result)
    {
        string name = JsonNamingPolicy.KebabCaseLower.ConvertName(result.Outcome.ToString());
        string outcome = result.Outcome switch
        {
            InvestigationOutcome.Failed => $"failed: {result.Error}",
            _ when result.Concluded is { } problem => $"{name} ({problem})",
            _ => name,
        };
        return result.TotalMs is { } ms
            ? string.Create(CultureInfo.InvariantCulture, $"{outcome}, {result.Calls.Count} calls, {ms / 1000:N0} s")
            : outcome;
    }

    // A case folder holds only inputs: the dumps and their labels.
    private int? RefuseOutputs(EvaluationOutputs outputs, IReadOnlyList<CorpusCase> cases, DirectoryInfo? investigations)
    {
        if (outputs is { Output: { } output, MarkdownOutput: { } markdown } && string.Equals(output.FullName, markdown.FullName, PathComparison))
        {
            return Fail(ErrorCode.InvalidArguments, $"--output and --markdown-output are the same file: {output.FullName}", null, outputs.Json);
        }

        string?[] folders = [outputs.Output?.DirectoryName, outputs.MarkdownOutput?.DirectoryName, investigations?.FullName];
        return cases.FirstOrDefault(c => folders.Any(f => string.Equals(f, c.Directory, PathComparison))) is { } inside
            ? Fail(ErrorCode.OutputNotWritable, $"Refusing to write into the folder of the corpus case {inside.Labels.Case}.", "Choose an output outside the case folders.", outputs.Json)
            : null;
    }

    private int WriteInvestigationEvaluation(EvaluationOutputs outputs, InvestigationEvaluation report)
    {
        // The Markdown file first: if it fails, standard output gets only the error.
        if (outputs.MarkdownOutput is not null && Save(outputs.MarkdownOutput, ToMarkdown(report, MarkdownReport.Write), outputs.Json) is { } markdownFailed)
        {
            return markdownFailed;
        }

        string text = outputs.Json ? JsonSerializer.Serialize(report, EvaluationJson.InvestigationEvaluation) : ToMarkdown(report, MarkdownReport.Write);
        if (outputs.Output is null)
        {
            _output.WriteLine(text);
        }
        else if (Save(outputs.Output, text, outputs.Json) is { } failed)
        {
            return failed;
        }

        return report.Corpus.Failed == 0 ? Success : Incomplete;
    }

    /// <summary>Where an evaluation of investigations goes: standard output or a file, and a Markdown copy.</summary>
    private sealed record EvaluationOutputs(bool Json, FileInfo? Output, FileInfo? MarkdownOutput);

    /// <summary>Reports each case as it is scored, on the thread that scored it, so the lines keep their order.</summary>
    private sealed class CaseProgress(Action<InvestigationCaseResult> report) : IProgress<InvestigationCaseResult>
    {
        public void Report(InvestigationCaseResult value) => report(value);
    }
}
