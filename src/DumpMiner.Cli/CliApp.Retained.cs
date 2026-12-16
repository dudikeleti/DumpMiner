// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>retained</c> command: what keeps the live objects alive, by root and by owner.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateRetained(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema retained-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };
        var skip = NonNegative("--skip", "Leave out this many of the largest roots and owners first.", 0);
        var top = NonNegative("--top", "List at most this many roots and owners; 0 lists all.", RetainedOptions.DefaultTop);
        var minBytes = NonNegative("--min-bytes", "List only roots and owners that retain at least this many bytes.", RetainedOptions.DefaultMinBytes);

        var command = new Command("retained", "Show what keeps the live objects of a dump alive: the bytes each root and each owner (a root and a chain of types) would free.")
        {
            dump,
            format,
            json,
            output,
            skip,
            top,
            minBytes,
        };
        foreach (Option option in dumpOptions)
        {
            command.Options.Add(option);
        }

        command.SetAction(parse => Retained(
            parse.GetRequiredValue(dump),
            parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
            parse.GetValue(output),
            new RetainedOptions { Skip = parse.GetValue(skip), Top = parse.GetValue(top), MinBytes = parse.GetValue(minBytes) },
            openOptions(parse)));
        return new FormattedCommand(command, json, format);
    }

    private int Retained(FileInfo dump, bool json, FileInfo? output, RetainedOptions options, DumpOpenOptions openOptions) =>
        ReadDump(dump, json, output, openOptions, session => RetainedAnalysis.Measure(session, options, _cancellationToken), Json.RetainedReport, MarkdownRetainedWriter.Write, report => report.Status);

    // Opens the dump, reads it with measure, and writes the report: the commands that read a dump in this process and
    // write one report of it. reading names the work for the message of a cancelled command.
    private int ReadDump<TReport>(
        FileInfo dump,
        bool json,
        FileInfo? output,
        DumpOpenOptions openOptions,
        Func<DumpSession, TReport> measure,
        JsonTypeInfo<TReport> jsonType,
        Action<TReport, TextWriter> writeMarkdown,
        Func<TReport, AnalysisStatus> status,
        string reading = "the heap was being measured")
    {
        if (CheckInputs(dump, openOptions, json) is { } failed)
        {
            return failed;
        }

        if (output is not null && (string.Equals(output.FullName, dump.FullName, PathComparison) || string.Equals(output.FullName, openOptions.DacPath, PathComparison)))
        {
            return Fail(ErrorCode.OutputNotWritable, $"Refusing to overwrite {output.FullName}: it is an input.", "Choose another --output file.", json);
        }

        DumpSession session;
        try
        {
            session = DumpSession.Open(dump.FullName, openOptions, _cancellationToken);
        }
        catch (Exception ex) when (IsOpenFailure(ex))
        {
            return OpenFailed(dump, ex, json);
        }

        TReport report;
        using (session)
        {
            try
            {
                OutOfMemoryHook();
                report = measure(session);
            }
            catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
            {
                return Fail(ErrorCode.Cancelled, $"Cancelled while {reading}.", null, json, Incomplete);
            }
            catch (InvalidDataException ex)
            {
                // Before the ClrMD catch below, so that an InvalidDataException from ClrMD keeps its message.
                return Fail(ErrorCode.DumpUnreadable, $"Cannot read {dump.FullName}: {ex.Message}", null, json);
            }
            catch (UnknownObjectException ex)
            {
                return Fail(ErrorCode.UnknownObject, ex.Message, ObjectReport.AddressHint, json);
            }
            catch (UnknownThreadException ex)
            {
                return Fail(ErrorCode.UnknownThread, ex.Message, StackThreadHint, json);
            }
            catch (ObjectSaveException ex)
            {
                return Fail(ErrorCode.OutputNotWritable, ex.Message, null, json);
            }
            catch (UnreadableMemoryException ex)
            {
                return Fail(ErrorCode.InvalidArguments, ex.Message, "Give --fill-unreadable to write zeros for the bytes the dump does not hold, or save a range it holds.", json);
            }
            catch (UnknownMethodException ex)
            {
                return Fail(ErrorCode.UnknownMethod, ex.Message, ex.InDynamicMethod ? null : MethodReport.AddressHint, json);
            }
            catch (UnknownTypeException ex)
            {
                return Fail(ErrorCode.UnknownType, ex.Message, ex.Hint ?? DecompileReport.TargetHint, json);
            }
            catch (ArgumentException ex) when (ex.GetType() == typeof(ArgumentException) && DumpSession.ClrMDFailure(ex) is null)
            {
                // An argument only the dump shows to be wrong, such as a type name two modules define; the message says what to give instead.
                return Fail(ErrorCode.InvalidArguments, ex.Message, null, json);
            }
            catch (Exception ex) when (OutOfResources.Error(ex, reading) is { } limit)
            {
                _error.WriteLine(ex);
                return Fail(limit.Code, limit.Message, limit.Hint, json);
            }
            catch (Exception ex) when (DumpSession.ClrMDFailure(ex) is { } failure)
            {
                _error.WriteLine(ex);
                return Fail(ErrorCode.DumpUnreadable, $"Cannot read {dump.FullName}: {failure}.", DumpSession.ClrMDFailureHint, json);
            }
            catch (UnmatchedCutException ex)
            {
                return Fail(ErrorCode.InvalidArguments, ex.Message, WhatIfAnalysis.CutHint, json);
            }
            catch (NotSupportedException ex)
            {
                return Fail(ErrorCode.ResourceLimit, ex.Message, null, json);
            }
            catch (IOException ex)
            {
                return Fail(ErrorCode.ResourceLimit, ex.Message, RetainedAnalysis.TemporarySpaceHint, json);
            }
        }

        string text = json ? JsonSerializer.Serialize(report, jsonType) : ToMarkdown(report, writeMarkdown);
        if (output is null)
        {
            _output.WriteLine(text);
        }
        else
        {
            if (Save(output, text, json) is { } notWritten)
            {
                return notWritten;
            }

            _error.WriteLine($"Report written to {output.FullName}.");
        }

        return status(report) == AnalysisStatus.Complete ? Success : Incomplete;
    }

    private static Option<T> NonNegative<T>(string name, string description, T defaultValue)
        where T : struct, IBinaryInteger<T>, IMinMaxValue<T> => new(name)
        {
            Description = description,
            DefaultValueFactory = _ => defaultValue,
            CustomParser = result =>
            {
                string text = result.Tokens is [var token] ? token.Value : "";
                if (T.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out T value))
                {
                    return value;
                }

                result.AddError(string.Create(CultureInfo.InvariantCulture, $"{name} must be a whole number from 0 to {T.MaxValue}, not '{text}'."));
                return default;
            },
        };
}
