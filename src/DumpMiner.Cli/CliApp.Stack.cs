// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>stack</c> command: one thread's frames with their IL offsets, source lines and stack roots.</summary>
internal sealed partial class CliApp
{
    private const string StackThreadHint = "Use a managed thread ID as `dumpminer threads` lists them.";

    private FormattedCommand CreateStack(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        (Option<string> format, Option<bool> json, Option<FileInfo?> output) = ReportOptions("stack-report");
        var thread = new Option<int>("--thread", "-t") { Description = "The thread's managed ID, as `threads` and findings give it.", Required = true };
        var skip = NonNegative("--skip", "Leave out this many frames first, from the innermost.", 0);
        var top = NonNegative("--top", "Show at most this many frames; 0 shows all.", StackOptions.DefaultTop);

        var command = new Command(
            "stack",
            "Show one thread's stack: each frame's method, stack pointer, IL offset and source line, and the objects it keeps alive.")
        {
            dump,
            format,
            json,
            output,
            thread,
            skip,
            top,
        };
        AddAll(command, dumpOptions);

        command.SetAction(parse =>
        {
            int managedThreadId = parse.GetValue(thread);
            var options = new StackOptions { Skip = parse.GetValue(skip), Top = parse.GetValue(top) };
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => StackReport.Read(session, managedThreadId, options, _cancellationToken),
                Json.StackReport, MarkdownStackWriter.Write, report => report.Status, "the stack was being read");
        });
        return new FormattedCommand(command, json, format);
    }
}
