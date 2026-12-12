// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>objects</c> command: the live objects of one type, largest first.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateObjects(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var type = new Option<string>("--type")
        {
            Description = "The full name of the type, as the types command lists it, such as System.Byte[] or (unknown type).",
        };
        type.Validators.Add(result =>
        {
            if (string.IsNullOrEmpty(result.GetValueOrDefault<string>()))
            {
                result.AddError("--type must name a type.");
            }
        });
        var minBytes = NonNegative("--min-bytes", "List only objects of at least this many bytes. Without --type, objects of every type from this size on.", 0L);
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema object-list-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };
        var top = NonNegative("--top", "List at most this many objects, largest first; 0 lists all.", ObjectListOptions.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many of the largest objects first.", 0);

        var command = new Command("objects", "Show the live objects of one type of a dump's heap, or of every type from a size on, largest first, with their addresses for the object and roots commands.")
        {
            dump,
            type,
            minBytes,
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

        command.Validators.Add(result =>
        {
            // The size as written: one that does not parse already has its own error.
            string? size = result.GetResult(minBytes)?.Tokens is [.., var last] ? last.Value : null;
            if (result.GetResult(type) is null && (size is null || (long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out long bytes) && bytes == 0)))
            {
                result.AddError("Name a type with --type, or a size with --min-bytes for the objects of every type from that size on.");
            }
        });
        command.SetAction(parse =>
        {
            var options = new ObjectListOptions { Type = parse.GetValue(type), MinBytes = parse.GetValue(minBytes), Top = parse.GetValue(top), Skip = parse.GetValue(skip) };
            return ReadDump(
                parse.GetRequiredValue(dump),
                parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
                parse.GetValue(output),
                openOptions(parse),
                session => ObjectListReport.Read(session, options, _cancellationToken),
                Json.ObjectListReport,
                MarkdownObjectListWriter.Write,
                report => report.Status);
        });
        return new FormattedCommand(command, json, format);
    }
}
