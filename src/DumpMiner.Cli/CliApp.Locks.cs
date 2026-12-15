// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>locks</c> command: the locks that threads wait for, who holds each and who waits for it.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateLocks(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema lock-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };
        var top = NonNegative("--top", "List at most this many locks; 0 lists all.", 0);
        var skip = NonNegative("--skip", "Leave out this many locks first.", 0);

        var command = new Command("locks", "Show the locks that threads of a dump wait for: who holds each lock and which threads wait for it.")
        {
            dump,
            format,
            json,
            output,
            top,
            skip,
        };
        foreach (Option option in dumpOptions)
        {
            command.Options.Add(option);
        }

        command.SetAction(parse =>
        {
            var options = new LockOptions { Top = parse.GetValue(top), Skip = parse.GetValue(skip) };
            return ReadDump(
                parse.GetRequiredValue(dump),
                parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
                parse.GetValue(output),
                openOptions(parse),
                session => LockReport.Read(session, options, _cancellationToken),
                Json.LockReport,
                MarkdownLockWriter.Write,
                report => report.Status,
                "the locks were being read");
        });
        return new FormattedCommand(command, json, format);
    }
}
