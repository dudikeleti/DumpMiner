// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>threads</c> command: the live managed threads, grouped by identical stack.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateThreads(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema thread-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };

        var command = new Command("threads", "Show the live managed threads of a dump, grouped by identical stack, most threads first.")
        {
            dump,
            format,
            json,
            output,
        };
        foreach (Option option in dumpOptions)
        {
            command.Options.Add(option);
        }

        command.SetAction(parse => ReadDump(
            parse.GetRequiredValue(dump),
            parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
            parse.GetValue(output),
            openOptions(parse),
            session => ThreadReport.Read(session, _cancellationToken),
            Json.ThreadReport,
            MarkdownThreadWriter.Write,
            report => report.Status,
            "the thread stacks were being read"));
        return new FormattedCommand(command, json, format);
    }
}
