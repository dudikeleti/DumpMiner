// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.CommandLine.Parsing;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>whatif</c> command: what the GC would free if some references were gone.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateWhatIf(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var cut = new Option<HeapCut[]>("--cut")
        {
            Description = "References to remove: root:<name>, field:<Type>.<field> or owner:<signature>, as a retained report names them. Repeat to remove several together.",
            Required = true,
            CustomParser = ParseCuts,
        };
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema whatif-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };
        var skip = NonNegative("--skip", "Leave out this many of the largest freed types and owners first.", 0);
        var top = NonNegative("--top", "List at most this many freed types and owners; 0 lists all.", RetainedOptions.DefaultTop);
        var minBytes = NonNegative("--min-bytes", "List only freed types and owners of at least this many bytes.", RetainedOptions.DefaultMinBytes);

        var command = new Command("whatif", "Show what the GC would free if some references were gone, and what would keep the rest alive.")
        {
            dump,
            cut,
            format,
            json,
            output,
            skip,
            top,
            minBytes,
        };
        foreach (Option option in dumpOptions)
        {
            command.Options.Add(option);
        }

        command.SetAction(parse => WhatIf(
            parse.GetRequiredValue(dump),
            parse.GetRequiredValue(cut),
            parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
            parse.GetValue(output),
            new RetainedOptions { Skip = parse.GetValue(skip), Top = parse.GetValue(top), MinBytes = parse.GetValue(minBytes) },
            openOptions(parse)));
        return new FormattedCommand(command, json, format);
    }

    private static HeapCut[] ParseCuts(ArgumentResult result)
    {
        List<HeapCut> cuts = new(result.Tokens.Count);
        foreach (Token token in result.Tokens)
        {
            if (!HeapCut.TryParse(token.Value, out HeapCut? cut, out string? error))
            {
                result.AddError(error);
            }
            else if (!cuts.Contains(cut))
            {
                cuts.Add(cut);
            }
        }

        return [.. cuts];
    }

    private int WhatIf(FileInfo dump, HeapCut[] cuts, bool json, FileInfo? output, RetainedOptions options, DumpOpenOptions openOptions) =>
        ReadDump(dump, json, output, openOptions, session => WhatIfAnalysis.Measure(session, cuts, options, _cancellationToken), Json.WhatIfReport, MarkdownWhatIfWriter.Write, report => report.Status);
}
