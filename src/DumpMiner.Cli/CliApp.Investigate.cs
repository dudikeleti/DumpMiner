// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Text.Json;
using DumpMiner.AI;
using DumpMiner.Analysis;
using DumpMiner.Engine;
using DumpMiner.Mcp;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>
/// The <c>investigate</c> command: a language model investigates a dump with the MCP server's tools, and every statement
/// of its conclusion is checked against the results it was shown.
/// </summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateInvestigate(Argument<FileInfo> dump, Option<bool> noVerifyOption, Option<Uri[]> symbolServerOption, Option<DirectoryInfo?> symbolCacheOption, Option<bool> offlineOption, Option<DirectoryInfo?> programOption)
    {
        var question = new Option<string?>("--question", "-q")
        {
            Description = "A question for the model to answer, with the evidence it rests on. Default: find out what is wrong with the process, if anything, and why.",
        };
        var about = new Option<string?>("--about")
        {
            Description = $"What the question is about, shown to the model before it starts, as kind:value with kind one of {string.Join(", ", PlaceKinds.Keys)}: object:0x7f3a2c01d2e8, thread:4 (managed thread ID), type:System.Byte[], lock:<address of the locked object>, module:Shop.dll, finding:F1.",
        };
        about.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<string?>() is not { } value)
            {
                return;
            }

            if (ParsePlace(value) is not { } place)
            {
                result.AddError($"--about must be kind:value with kind one of {string.Join(", ", PlaceKinds.Keys)}, such as object:0x7f3a2c01d2e8.");
            }
            else if (Investigator.PlaceProblem(place) is { } problem)
            {
                result.AddError($"--about {value}: {problem}");
            }
        });
        var maxToolCalls = new Option<int>("--max-tool-calls")
        {
            Description = $"Most tool calls the model may ask for after the {IInvestigationTools.OpeningCalls.Count} that every investigation opens with; 0 asks for a conclusion from those alone.",
            DefaultValueFactory = _ => Investigator.DefaultMaxToolCalls,
        };
        maxToolCalls.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() is < 0 or > Investigator.MostToolCalls)
            {
                result.AddError($"--max-tool-calls must be from 0 to {Investigator.MostToolCalls}.");
            }
        });

        ModelOptions modelOptions = CreateModelOptions();
        var includePaths = new Option<bool>("--include-paths")
        {
            Description = "Also send file paths. By default the dump's, runtime's and DAC's paths become file names and other paths become <path>, because they can contain user and machine names.",
        };
        var includeExceptionMessages = new Option<bool>("--include-exception-messages")
        {
            Description = "Also send exception messages. They are text from the process's memory and can contain personal data or secrets.",
        };
        var includeObjectContents = new Option<bool>("--include-object-contents")
        {
            Description = "Also send the text of strings and the elements of arrays of numbers, characters and Booleans that the model reads. They are the process's data and can contain passwords, tokens and personal data.",
        };
        var traceSources = new Option<FileInfo?>("--trace-sources")
        {
            Description = "A JSON file naming your observability MCP servers (such as Datadog's) and the tool calls that ask them about a trace. The model may then ask them about a trace the dump shows; only its trace ID, span ID and a time window around its start leave this machine. See docs/investigate.md.",
        };
        var dryRun = new Option<bool>("--dry-run") { Description = "Make the opening tool calls and show exactly what would be sent to the model first, and send nothing." };
        var format = new Option<string>("--format")
        {
            Description = "Output format: markdown for people, json for programs (schema: dumpminer schema investigation).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the investigation to this file instead of standard output." };

        var command = new Command(
            "investigate",
            "Investigate a dump with a language model that calls DumpMiner's tools, as an agent would over MCP. The rules' verdict stands; the model's conclusion is checked against the tool results it cites, and lowered when they do not support it.")
        {
            dump,
            question,
            about,
            maxToolCalls,
            modelOptions.Provider,
            modelOptions.Model,
            modelOptions.Endpoint,
            modelOptions.ApiKeyVariable,
            modelOptions.Timeout,
            includePaths,
            includeExceptionMessages,
            includeObjectContents,
            traceSources,
            dryRun,
            format,
            json,
            output,
            noVerifyOption,
            symbolServerOption,
            symbolCacheOption,
            offlineOption,
            programOption,
        };
        command.Validators.Add(result =>
        {
            if (result.GetValue(about) is not null && string.IsNullOrWhiteSpace(result.GetValue(question)))
            {
                result.AddError("--about needs --question: it says what a question is about.");
            }
        });
        command.SetAction((parse, _) =>
        {
            var request = new InvestigationRequest
            {
                Question = parse.GetValue(question) is { } asked && !string.IsNullOrWhiteSpace(asked) ? asked.Trim() : null,
                Place = parse.GetValue(about) is { } place ? ParsePlace(place) : null,
                MaxToolCalls = parse.GetValue(maxToolCalls),
                IncludePaths = parse.GetValue(includePaths),
                IncludeExceptionMessages = parse.GetValue(includeExceptionMessages),
                IncludeObjectContents = parse.GetValue(includeObjectContents),
            };
            TextWriter log = TextWriter.Synchronized(_error);
            var settings = new McpServerSettings
            {
                Engine = CurrentEngine(),
                Log = log.WriteLine,
                IncludePaths = request.IncludePaths,
                IncludeExceptionMessages = request.IncludeExceptionMessages,
                IncludeObjectContents = request.IncludeObjectContents,
                MaxOpenDumps = 1,
                VerifyDacSignature = !parse.GetValue(noVerifyOption),
                SymbolServers = parse.GetValue(symbolServerOption) is { Length: > 0 } servers ? servers : null,
                SymbolCache = parse.GetValue(symbolCacheOption)?.FullName,
                Offline = parse.GetValue(offlineOption),
                ProgramFolder = parse.GetValue(programOption)?.FullName,
            };
            return InvestigateAsync(
                parse.GetRequiredValue(dump),
                request,
                settings,
                dryRun => modelOptions.Resolve(parse, _environment, dryRun),
                parse.GetValue(traceSources),
                parse.GetValue(dryRun),
                parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
                parse.GetValue(output));
        });
        return new FormattedCommand(command, json, format);
    }

    private static readonly Dictionary<string, PlaceKind> PlaceKinds = new(StringComparer.Ordinal)
    {
        ["object"] = PlaceKind.HeapObject,
        ["thread"] = PlaceKind.Thread,
        ["type"] = PlaceKind.Type,
        ["lock"] = PlaceKind.Lock,
        ["method"] = PlaceKind.Method,
        ["module"] = PlaceKind.Module,
        ["finding"] = PlaceKind.Finding,
        ["evidence"] = PlaceKind.Evidence,
    };

    private static InvestigationPlace? ParsePlace(string text) =>
        text.Split(':', 2) is [var kind, var value] && PlaceKinds.TryGetValue(kind.Trim(), out PlaceKind placeKind) && value.Trim() is { Length: > 0 } trimmed
            ? new InvestigationPlace { Kind = placeKind, Value = trimmed }
            : null;

    private async Task<int> InvestigateAsync(
        FileInfo dump,
        InvestigationRequest request,
        McpServerSettings tools,
        Func<bool, ModelSettings> resolveSettings,
        FileInfo? traceSourcesFile,
        bool dryRun,
        bool json,
        FileInfo? output)
    {
        if (!dump.Exists)
        {
            return NotFound(dump, json);
        }

        if (output is not null && string.Equals(output.FullName, dump.FullName, PathComparison))
        {
            return Fail(ErrorCode.OutputNotWritable, $"Refusing to overwrite {output.FullName}: it is the dump.", "Choose another --output file.", json);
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

        TraceSources? traceSources = null;
        if (traceSourcesFile is not null)
        {
            try
            {
                traceSources = TraceSources.Load(traceSourcesFile.FullName, _environment, tools.Log);
            }
            catch (TraceSourceException ex)
            {
                return Fail(ErrorCode.InvalidArguments, ex.Message, "Fix --trace-sources as docs/investigate.md describes.", json);
            }
        }

        await using TraceSources? sources = traceSources;
        Investigation investigation;
        try
        {
            await using InvestigationToolHost host = await InvestigationToolHost.OpenAsync(dump.FullName, tools, null, traceSources, _cancellationToken).ConfigureAwait(false);
            using var connection = ModelConnection.Create(settings);
            var investigator = new Investigator(connection, _runner.Rules);
            if (!dryRun)
            {
                ModelInfo model = connection.Model;
                _error.WriteLine($"Investigating with {model.Name} at {model.Endpoint}{(model.IsLocal ? " (this machine)" : "")}. This can take many minutes.");
            }

            investigation = dryRun
                ? await investigator.PrepareAsync(host, request, _cancellationToken).ConfigureAwait(false)
                : await investigator.InvestigateAsync(host, request, _cancellationToken).ConfigureAwait(false);
        }
        catch (EngineException ex)
        {
            return Fail(ex.Error.Code, ex.Error.Message, ex.Error.Hint, json);
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
            return Fail(ErrorCode.Cancelled, "Cancelled during the investigation.", null, json, Incomplete);
        }

        if (investigation.Error is { } error)
        {
            _error.WriteLine(error.Hint is null ? error.Message : $"{error.Message} {error.Hint}");
        }

        string text = json ? JsonSerializer.Serialize(investigation, Json.Investigation) : ToMarkdown(investigation, MarkdownInvestigationWriter.Write);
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
            _error.WriteLine($"Investigation written to {output.FullName}.");
        }

        return investigation.Status != InvestigationStatus.Failed && investigation.RulesVerdict is { Kind: not VerdictKind.NotAnalyzed } ? Success : Incomplete;
    }
}
