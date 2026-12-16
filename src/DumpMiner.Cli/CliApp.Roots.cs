// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>roots</c> command: the roots that keep one heap object alive, each with a shortest chain to it.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateRoots(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        Argument<ulong> address = AddressArgument();
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema root-path-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };
        var skip = NonNegative("--skip", "Leave out this many of the nearest roots first.", 0);
        var maxPaths = NonNegative("--max-paths", "Show at most this many roots, each with its shortest chain; 0 shows all.", RootPathOptions.DefaultMaxPaths);
        var maxSteps = NonNegative("--max-steps", "Show at most this many steps of each chain, those nearest the root and the object; 0 shows all.", RootPathOptions.DefaultMaxSteps);

        var command = new Command("roots", "Show why an object of a dump's heap is alive: each root that reaches it, with a shortest chain of references.")
        {
            dump,
            address,
            format,
            json,
            output,
            skip,
            maxPaths,
            maxSteps,
        };
        foreach (Option option in dumpOptions)
        {
            command.Options.Add(option);
        }

        command.SetAction(parse =>
        {
            var options = new RootPathOptions { Skip = parse.GetValue(skip), MaxPaths = parse.GetValue(maxPaths), MaxSteps = parse.GetValue(maxSteps) };
            ulong start = parse.GetValue(address);
            return ReadDump(
                parse.GetRequiredValue(dump),
                parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
                parse.GetValue(output),
                openOptions(parse),
                session => RootIndex.Find(session, start, options, _cancellationToken),
                Json.RootPathReport,
                MarkdownRootPathWriter.Write,
                report => report.Status,
                "the roots were being searched");
        });
        return new FormattedCommand(command, json, format);
    }
}
