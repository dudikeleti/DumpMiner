// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>whatis</c> command: what an address or a metadata token is in the dump.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateWhatIs(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("whatis-report");
        var value = new Argument<string>("value")
        {
            Description = "An address as 0x and hexadecimal digits, a metadata token as 0x and 8 hexadecimal digits, or a token after a module's file name, as App.dll!0x06000002.",
        };
        var command = new Command(
            "whatis",
            "Show what an address or a metadata token is in the dump: an object or a place inside one, a method table, a method descriptor, native code, a module's image, a thread's stack, a GC handle, a loader heap, or the type, field or method a token names in each module that defines it.")
        {
            dump, value, format, json, output,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse => ReadDump(
            parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
            session => WhatIsReport.Read(session, parse.GetRequiredValue(value), _cancellationToken),
            Json.WhatIsReport, MarkdownWhatIsWriter.Write, report => report.Status, "the value was being looked up"));
        return new FormattedCommand(command, json, format);
    }
}
