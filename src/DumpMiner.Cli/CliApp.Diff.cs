// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>diff</c> command: compares the live objects of dumps of one process to find what grew.</summary>
internal sealed partial class CliApp
{
    private DiffCommand CreateDiff(Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var dumps = new Argument<FileInfo[]>("dumps") { Description = "Two or more dumps of one process, oldest first.", Arity = ArgumentArity.OneOrMore };
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema diff-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };
        var top = new Option<int>("--top")
        {
            Description = "List at most this many changed types, growing ones first; 0 lists all.",
            DefaultValueFactory = _ => DiffOptions.DefaultTop,
        };
        var minBytes = new Option<long>("--min-bytes")
        {
            Description = "A type grows when its bytes rise in every interval by their share of this many bytes.",
            DefaultValueFactory = _ => DiffOptions.DefaultMinBytes,
        };
        var minCount = new Option<long>("--min-count")
        {
            Description = "A type grows when its count rises in every interval by its share of this many objects.",
            DefaultValueFactory = _ => DiffOptions.DefaultMinCount,
        };

        var command = new Command("diff", "Compare dumps of one process, taken one after another, to find which types of live objects grew.")
        {
            dumps,
            format,
            json,
            output,
            top,
            minBytes,
            minCount,
        };
        foreach (Option option in dumpOptions)
        {
            command.Options.Add(option);
        }

        command.SetAction(parse => Diff(
            parse.GetRequiredValue(dumps),
            parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
            parse.GetValue(output),
            new DiffOptions
            {
                Dump = openOptions(parse),
                Top = parse.GetValue(top),
                MinBytes = parse.GetValue(minBytes),
                MinCount = parse.GetValue(minCount),
            }));
        return new DiffCommand(command, json, format);
    }

    private int Diff(FileInfo[] dumps, bool json, FileInfo? output, DiffOptions options)
    {
        if (dumps.Length < 2)
        {
            return Fail(ErrorCode.InvalidArguments, "diff needs at least two dumps.", "Give the dumps of one process, oldest first.", json);
        }

        if (options.Top < 0 || options.MinBytes < 0 || options.MinCount < 0)
        {
            return Fail(ErrorCode.InvalidArguments, "--top, --min-bytes and --min-count cannot be negative.", null, json);
        }

        foreach (FileInfo dump in dumps)
        {
            if (CheckInputs(dump, options.Dump, json) is { } failed)
            {
                return failed;
            }
        }

        if (output is not null && (dumps.Any(d => string.Equals(output.FullName, d.FullName, PathComparison)) || string.Equals(output.FullName, options.Dump.DacPath, PathComparison)))
        {
            return Fail(ErrorCode.OutputNotWritable, $"Refusing to overwrite {output.FullName}: it is an input of the diff.", "Choose another --output file.", json);
        }

        int current = 0;
        DiffReport report;
        try
        {
            report = DumpDiff.Compare(
                [.. dumps.Select(d => d.FullName)],
                options,
                index =>
                {
                    current = index;
                    _error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[{index + 1}/{dumps.Length}] {dumps[index].FullName}"));
                },
                _cancellationToken);
        }
        catch (Exception ex) when (IsOpenFailure(ex))
        {
            return ex is OperationCanceledException
                ? Fail(ErrorCode.Cancelled, "Cancelled before every dump was compared.", null, json, Incomplete)
                : OpenFailed(dumps[current], ex, json);
        }

        string text = json ? JsonSerializer.Serialize(report, Json.DiffReport) : ToMarkdown(report, MarkdownDiffWriter.Write);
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

            _error.WriteLine($"{report.Verdict.Text} Report written to {output.FullName}.");
        }

        return report.Status == DiffStatus.Complete ? Success : Incomplete;
    }

    private sealed record DiffCommand(Command Command, Option<bool> Json, Option<string> Format);
}
