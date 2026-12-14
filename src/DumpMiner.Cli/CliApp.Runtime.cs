// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>runtime</c> command: what the runtime keeps of the code it loaded.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateRuntime(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("runtime-report");
        var type = new Option<string>("--type")
        {
            Description = "Show what the runtime keeps of this type: its method table as 0x and hexadecimal digits, or the full name of a loaded type.",
        };
        var command = new Command(
            "runtime",
            "Show the runtime's application domains with their loader heaps and the JIT compiler's code heaps, or with --type one type's method table, slots, interface map and static fields with their values.")
        {
            dump, type, format, json, output,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            string? target = parse.GetValue(type);
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => target is null ? RuntimeReport.ReadDomains(session, _cancellationToken) : RuntimeReport.ReadType(session, target, _cancellationToken),
                Json.RuntimeReport, MarkdownRuntimeWriter.Write, report => report.Status, "the runtime was being read");
        });
        return new FormattedCommand(command, json, format);
    }
}
