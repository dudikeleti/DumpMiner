// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>types</c> command: the objects of the heap by type, most bytes first.</summary>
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
        var minBytes = NonNegative("--min-bytes", "List only types whose objects counted take at least this many bytes.", 0L);
        var name = new Option<string?>("--name") { Description = "List only types whose full name contains this text, ignoring case." };
        var liveness = LivenessOption("count");
        var generation = GenerationOption("count");
        var byMethodTable = new Option<bool>("--by-method-table")
        {
            Description = "List each type once per method table, with its module, as SOS dumpheap -stat does, rather than adding up types of the same name from several load contexts.",
        };

        var command = new Command("types", "Show the objects of a dump's heap by type, most bytes first: the live ones, or the dead ones or all of them.")
        {
            dump,
            format,
            json,
            output,
            top,
            skip,
            minBytes,
            name,
            liveness,
            generation,
            byMethodTable,
        };
        foreach (Option option in dumpOptions)
        {
            command.Options.Add(option);
        }

        command.SetAction(parse =>
        {
            var options = new TypeOptions
            {
                Top = parse.GetValue(top),
                Skip = parse.GetValue(skip),
                MinBytes = parse.GetValue(minBytes),
                NameContains = parse.GetValue(name),
                Liveness = LivenessValues[parse.GetRequiredValue(liveness)],
                Generation = parse.GetValue(generation) is { } part ? GenerationValues[part] : null,
                ByMethodTable = parse.GetValue(byMethodTable),
            };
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

    // The --liveness and --generation values, as the reports spell them.
    private static Dictionary<string, Liveness> LivenessValues { get; } = Enum.GetValues<Liveness>()
        .ToDictionary(l => System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(l.ToString()), StringComparer.Ordinal);

    private static Dictionary<string, ObjectGeneration> GenerationValues { get; } = Enum.GetValues<ObjectGeneration>()
        .Where(g => g != ObjectGeneration.Unknown)
        .ToDictionary(g => System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(g.ToString()), StringComparer.Ordinal);

    private static Option<string> LivenessOption(string verb)
    {
        var option = new Option<string>("--liveness")
        {
            Description = $"Which objects to {verb}: live (a static or thread-static field, a GC handle, a stack or the finalization queue reaches them), dead (none does: the next collection of their generation frees them) or all (both, as SOS dumpheap without -live).",
            DefaultValueFactory = _ => "live",
        };
        option.AcceptOnlyFromAmong([.. LivenessValues.Keys]);
        return option;
    }

    private static Option<string?> GenerationOption(string verb)
    {
        var option = new Option<string?>("--generation")
        {
            Description = $"Only {verb} the objects of this part of the heap, as SOS dumpgen: {string.Join(", ", GenerationValues.Keys)}.",
        };
        option.AcceptOnlyFromAmong([.. GenerationValues.Keys]);
        return option;
    }
}
