// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>referrers</c> command: the roots and live objects that reference one heap object.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateReferrers(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        Argument<ulong> address = AddressArgument();
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema referrer-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };
        var type = new Option<string?>("--type") { Description = "List only the referrers of this type, by its full name as the report counts them." };
        var skip = NonNegative("--skip", "Skip this many referrers, to list the next page.", 0);
        var top = NonNegative("--top", "List at most this many referrers; 0 lists all. Every referrer is counted by type either way.", ReferrerOptions.DefaultTop);

        var command = new Command("referrers", "Show what references an object of a dump's heap: the roots that hold it directly, and each live object whose field or element holds it.")
        {
            dump,
            address,
            format,
            json,
            output,
            type,
            skip,
            top,
        };
        foreach (Option option in dumpOptions)
        {
            command.Options.Add(option);
        }

        command.SetAction(parse =>
        {
            var options = new ReferrerOptions { Type = parse.GetValue(type), Skip = parse.GetValue(skip), Top = parse.GetValue(top) };
            ulong start = parse.GetValue(address);
            return ReadDump(
                parse.GetRequiredValue(dump),
                parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
                parse.GetValue(output),
                openOptions(parse),
                session => RootIndex.FindReferrers(session, start, options, _cancellationToken),
                Json.ReferrerReport,
                MarkdownReferrerWriter.Write,
                report => report.Status,
                "the referrers were being searched");
        });
        return new FormattedCommand(command, json, format);
    }
}
