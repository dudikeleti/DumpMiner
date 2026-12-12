// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>object</c> command: one heap object's type, size, fields, elements or text.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateObject(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        Argument<ulong> address = AddressArgument();
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema object-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };
        var maxElements = NonNegative("--max-elements", "Show at most this many elements of an array; 0 shows all.", ObjectOptions.DefaultMaxElements);
        var elementOffset = NonNegative("--element-offset", "Start at this element of an array.", 0);
        var maxText = NonNegative("--max-text", "Show at most this many characters of a string; 0 shows all.", ObjectOptions.DefaultMaxTextLength);
        var retained = new Option<bool>("--retained")
        {
            Description = "Also measure what the object keeps alive and what keeps it alive. This walks the whole heap, as the retained command does.",
        };

        var command = new Command("object", "Show one object of a dump's heap: its type, size and fields, or an array's elements, or a string's text.")
        {
            dump,
            address,
            format,
            json,
            output,
            maxElements,
            elementOffset,
            maxText,
            retained,
        };
        foreach (Option option in dumpOptions)
        {
            command.Options.Add(option);
        }

        command.SetAction(parse =>
        {
            var options = new ObjectOptions
            {
                ElementOffset = parse.GetValue(elementOffset),
                MaxElements = parse.GetValue(maxElements),
                MaxTextLength = parse.GetValue(maxText),
                Retained = parse.GetValue(retained),
            };
            ulong start = parse.GetValue(address);
            return ReadDump(
                parse.GetRequiredValue(dump),
                parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat,
                parse.GetValue(output),
                openOptions(parse),
                session => ObjectReport.Read(session, start, options, _cancellationToken),
                Json.ObjectReport,
                MarkdownObjectWriter.Write,
                report => report.Status,
                options.Retained ? "the heap was being measured" : "the object was being read");
        });
        return new FormattedCommand(command, json, format);
    }

    // The address of an object, as findings, paths and fields give it: 0x and hexadecimal digits.
    private static Argument<ulong> AddressArgument() => new("address")
    {
        Description = "Where the object starts, such as 0x7f3a2c01d2e8, as findings, evidence and other objects' fields give it.",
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
}
