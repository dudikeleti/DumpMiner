// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>stack</c> command: one thread's frames with their IL offsets, source lines and stack roots, and its native frames.</summary>
internal sealed partial class CliApp
{
    private const string StackThreadHint = "Use a managed thread ID as `dumpminer threads` lists them, or an operating system thread ID with --os-thread.";

    private FormattedCommand CreateStack(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        (Option<string> format, Option<bool> json, Option<FileInfo?> output) = ReportOptions("stack-report");
        var thread = new Option<int?>("--thread", "-t") { Description = "The thread's managed ID, as `threads` and findings give it." };
        var osThread = new Option<uint?>("--os-thread")
        {
            Description = "Instead of --thread, the thread's operating system ID, in decimal or as 0x and hexadecimal digits: any thread of the dump, also one .NET does not know, whose frames are then all native.",
            CustomParser = result =>
            {
                string text = result.Tokens is [var token] ? token.Value : "";
                if (ParseThreadId(text) is { } id)
                {
                    return id;
                }

                result.AddError($"--os-thread must be a thread ID in decimal or as 0x and hexadecimal digits, not '{text}'.");
                return null;
            },
        };
        var skip = NonNegative("--skip", "Leave out this many frames first, from the innermost.", 0);
        var top = NonNegative("--top", "Show at most this many frames; 0 shows all.", StackOptions.DefaultTop);

        var command = new Command(
            "stack",
            "Show one thread's stack, innermost first: each managed frame's method, stack pointer, IL offset and source line, and the objects it keeps alive; on x64 Windows and Linux dumps also the native frames between them, by module and exported function.")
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
            if ((result.GetValue(thread) is null) == (result.GetValue(osThread) is null))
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

    private static uint? ParseThreadId(string text) =>
        text.AsSpan() is ['0', 'x' or 'X', .. var digits]
            ? uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint hex) ? hex : null
            : uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint value) ? value : null;
}
