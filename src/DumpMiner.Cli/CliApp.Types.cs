// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>types</c> command: the live objects of the heap by type, most bytes first.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateTypes(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema type-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };
        var top = NonNegative("--top", "List at most this many types; 0 lists all.", TypeOptions.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many of the types first, most bytes first.", 0);
        var minBytes = NonNegative("--min-bytes", "List only types whose live objects take at least this many bytes.", 0L);
        var name = new Option<string?>("--name") { Description = "List only types whose full name contains this text, ignoring case." };

        var command = new Command("types", "Show the live objects of a dump's heap by type, most bytes first.")
        {
            dump,
            format,
            json,
            output,
            top,
            skip,
            minBytes,
            name,
        };
        foreach (Option option in dumpOptions)
        {
            command.Options.Add(option);
        }

        command.SetAction(parse =>
        {
            var options = new TypeOptions { Top = parse.GetValue(top), Skip = parse.GetValue(skip), MinBytes = parse.GetValue(minBytes), NameContains = parse.GetValue(name) };
            return ReadDump(
                parse.GetRequiredValue(dump),
                parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
                parse.GetValue(output),
                openOptions(parse),
                session => TypeReport.Read(session, options, _cancellationToken),
                Json.TypeReport,
                MarkdownTypeWriter.Write,
                report => report.Status);
        });
        return new FormattedCommand(command, json, format);
    }
}
