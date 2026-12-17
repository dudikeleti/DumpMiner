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
    private const string StackThreadHint = "Use a managed thread ID (--thread) or an OS thread ID (--os-thread) as `dumpminer threads` lists them.";

    private FormattedCommand CreateStack(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        (Option<string> format, Option<bool> json, Option<FileInfo?> output) = ReportOptions("stack-report");
        var thread = new Option<int?>("--thread", "-t") { Description = "The thread's managed ID, as `threads` and findings give it." };
        var osThread = new Option<uint?>("--os-thread")
        {
            Description = "Instead of --thread, the thread's operating system ID, as `threads`, native debuggers and crash reports give it, such as 0x1e58 or 7768.",
            CustomParser = result =>
            {
                string text = result.Tokens is [var token] ? token.Value : "";
                if (StackReport.TryParseOSThreadId(text, out uint id))
                {
                    return id;
                }

                result.AddError($"The OS thread ID must be {StackReport.OSThreadIdFormat}, not '{text}'.");
                return null;
            },
        };
        var skip = NonNegative("--skip", "Leave out this many frames first, from the innermost.", 0);
        var top = NonNegative("--top", "Show at most this many frames; 0 shows all.", StackOptions.DefaultTop);

        var command = new Command(
            "stack",
            "Show one thread's stack, by its managed or OS thread ID, innermost first: each managed frame's method, stack pointer, IL offset and source line, and the objects it keeps alive; on x64 Windows and Linux dumps also the native frames between them, by module and function, named from the module's symbol table, debug file, PDB or exports.")
        {
            dump,
            format,
            json,
            output,
            thread,
            osThread,
            skip,
            top,
        };
        AddAll(command, dumpOptions);
        command.Validators.Add(result =>
        {
            // Whether each was given: the value of one that does not parse is not read here, its own error says why.
            if ((result.GetResult(thread) is null) == (result.GetResult(osThread) is null))
            {
                result.AddError("Give either --thread or --os-thread.");
            }
        });

        command.SetAction(parse =>
        {
            int? managedThreadId = parse.GetValue(thread);
            uint? osThreadId = parse.GetValue(osThread);
            var options = new StackOptions { Skip = parse.GetValue(skip), Top = parse.GetValue(top) };
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => managedThreadId is { } managed
                    ? StackReport.Read(session, managed, options, _cancellationToken)
                    : StackReport.ReadOSThread(session, osThreadId!.Value, options, _cancellationToken),
                Json.StackReport, MarkdownStackWriter.Write, report => report.Status, "the stack was being read");
        });
        return new FormattedCommand(command, json, format);
    }
}
