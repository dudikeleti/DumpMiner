// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>method</c> command: one method's compilation, native code ranges, IL, exception clauses, locals and IL-to-native map.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateMethod(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var address = new Argument<ulong>("address")
        {
            Description = "The method's descriptor (methodDesc), or an address in its native code such as a frame's instruction pointer, as 0x followed by hexadecimal digits.",
            CustomParser = result =>
            {
                string text = result.Tokens is [var token] ? token.Value : "";
                if (ObjectReport.TryParseAddress(text, out ulong value))
                {
                    return value;
                }

                result.AddError($"The address must be {ObjectReport.AddressFormat}, not '{text}'.");
                return 0;
            },
        };
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema method-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };

        var command = new Command("method", "Show one method of a dump: how it was compiled, where its native code is, its IL with exception clauses and local variables, and which native code each IL offset became.")
        {
            dump,
            address,
            format,
            json,
            output,
        };
        foreach (Option option in dumpOptions)
        {
            command.Options.Add(option);
        }

        command.SetAction(parse =>
        {
            ulong start = parse.GetValue(address);
            return ReadDump(
                parse.GetRequiredValue(dump),
                parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
                parse.GetValue(output),
                openOptions(parse),
                session => MethodReport.Read(session, start),
                Json.MethodReport,
                MarkdownMethodWriter.Write,
                report => report.Status,
                "the method was being read");
        });
        return new FormattedCommand(command, json, format);
    }
}
