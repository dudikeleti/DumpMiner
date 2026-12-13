// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>compare-objects</c> command: two heap objects' fields, two arrays' elements or two strings, compared.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateCompareObjects(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        Argument<ulong> left = AddressArgument("left", "Where the first object starts");
        Argument<ulong> right = AddressArgument("right", "Where the second object starts");
        (Option<string> format, Option<bool> json, Option<FileInfo?> output) = ReportOptions("object-comparison");
        var maxElements = NonNegative("--max-elements", "List at most this many elements that differ between two arrays; 0 lists all. Every element is compared.", ComparisonOptions.DefaultMaxElements);
        var elementOffset = NonNegative("--element-offset", "List the elements that differ from this index on.", 0);

        var command = new Command(
            "compare-objects",
            "Compare two objects of a dump's heap: their fields by name, or two arrays element by element, or two strings, without showing their text.")
        {
            dump,
            left,
            right,
            format,
            json,
            output,
            maxElements,
            elementOffset,
        };
        AddAll(command, dumpOptions);

        command.SetAction(parse =>
        {
            var options = new ComparisonOptions { ElementOffset = parse.GetValue(elementOffset), MaxElements = parse.GetValue(maxElements) };
            ulong first = parse.GetValue(left);
            ulong second = parse.GetValue(right);
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => ObjectComparison.Compare(session, first, second, options, _cancellationToken),
                Json.ObjectComparison, MarkdownObjectComparisonWriter.Write, comparison => comparison.Status, "the objects were being compared");
        });
        return new FormattedCommand(command, json, format);
    }
}
