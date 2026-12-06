// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>memory</c> command: where the dumped process's memory goes.</summary>
internal sealed partial class CliApp
{
    private MemoryCommand CreateMemory(Argument<FileInfo> dump, Option<FileInfo?> output, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema memory-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var noFreeSpace = new Option<bool>("--no-free-space")
        {
            Description = "Do not walk the managed heap to measure free space between objects, which takes seconds on a large heap.",
        };
        var command = new Command(
            "memory",
            "Show where the process's memory goes: the managed heap, the runtime, thread stacks, images, mapped files, and native memory nothing accounts for.")
        {
            dump,
            format,
            json,
            output,
            noFreeSpace,
        };
        foreach (Option option in dumpOptions)
        {
            command.Options.Add(option);
        }

        command.SetAction(parse => Memory(
            parse.GetRequiredValue(dump),
            parse.GetValue(json) ? JsonFormat : parse.GetRequiredValue(format),
            parse.GetValue(output),
            new MemoryOptions { MeasureFreeSpace = !parse.GetValue(noFreeSpace) },
            openOptions(parse)));
        return new MemoryCommand(command, json, format);
    }

    private int Memory(FileInfo dump, string format, FileInfo? output, MemoryOptions memory, DumpOpenOptions options)
    {
        bool json = format == JsonFormat;
        if (CheckInputs(dump, options, json) is { } failed)
        {
            return failed;
        }

        if (output is not null && (string.Equals(output.FullName, dump.FullName, PathComparison) || string.Equals(output.FullName, options.DacPath, PathComparison)))
        {
            return Fail(ErrorCode.OutputNotWritable, $"Refusing to overwrite {output.FullName}: it is an input of the measurement.", "Choose another --output file.", json);
        }

        DumpSession session;
        try
        {
            session = DumpSession.Open(dump.FullName, options, _cancellationToken);
        }
        catch (Exception ex) when (IsOpenFailure(ex))
        {
            return OpenFailed(dump, ex, json);
        }

        MemoryReport report;
        using (session)
        {
            try
            {
                report = MemoryComposition.Measure(session, memory, _cancellationToken);
            }
            catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
            {
                return Fail(ErrorCode.Cancelled, "Cancelled before the memory was measured.", null, json, Incomplete);
            }
        }

        string text = json ? JsonSerializer.Serialize(report, Json.MemoryReport) : ToMarkdown(report, MarkdownMemoryWriter.Write);
        if (output is null)
        {
            _output.WriteLine(text);
        }
        else if (Save(output, text, json) is { } notWritten)
        {
            return notWritten;
        }

        return report.Status == AnalysisStatus.Complete ? Success : Incomplete;
    }

    private sealed record MemoryCommand(Command Command, Option<bool> Json, Option<string> Format);
}
