// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>
/// The commands that list what the runtime keeps about its heap: <c>handles</c>, <c>finalizer</c>, <c>segments</c> and
/// <c>exceptions</c>.
/// </summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateHandles(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("handle-report");
        var kind = new Option<string[]>("--kind")
        {
            Description = $"List only handles of this kind: {string.Join(", ", HandleKinds.Keys)}. Repeat it for several.",
            AllowMultipleArgumentsPerToken = false,
        };
        kind.AcceptOnlyFromAmong([.. HandleKinds.Keys]);
        var type = new Option<string>("--type") { Description = "List only handles whose object has this full type name, as the types command lists it." };
        var top = NonNegative("--top", "List at most this many handles; 0 lists all.", HandleOptions.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many handles first.", 0);
        var command = new Command("handles", "Show the GC handles of a dump: the strong, pinned, weak and dependent references the runtime keeps to heap objects.")
        {
            dump, kind, type, format, json, output, top, skip,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            var options = new HandleOptions
            {
                Kinds = [.. (parse.GetValue(kind) ?? []).Select(k => HandleKinds[k])],
                Type = parse.GetValue(type),
                Top = parse.GetValue(top),
                Skip = parse.GetValue(skip),
            };
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => HandleReport.Read(session, options, _cancellationToken),
                Json.HandleReport, MarkdownHandleWriter.Write, report => report.Status, "the handles were being read");
        });
        return new FormattedCommand(command, json, format);
    }

    private FormattedCommand CreateFinalizer(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("finalizer-queue-report");
        var ready = new Option<bool>("--ready") { Description = "List only objects queued for the finalizer thread." };
        var type = new Option<string>("--type") { Description = "List only objects of this full type name, as the types command lists it." };
        var top = NonNegative("--top", "List at most this many objects; 0 lists all.", FinalizerQueueOptions.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many objects first.", 0);
        var command = new Command("finalizer", "Show the objects of a dump whose finalizers are still to run: those queued for the finalizer thread, and those registered for finalization.")
        {
            dump, ready, type, format, json, output, top, skip,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            var options = new FinalizerQueueOptions { ReadyOnly = parse.GetValue(ready), Type = parse.GetValue(type), Top = parse.GetValue(top), Skip = parse.GetValue(skip) };
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => FinalizerQueueReport.Read(session, options, _cancellationToken),
                Json.FinalizerQueueReport, MarkdownFinalizerQueueWriter.Write, report => report.Status, "the finalization queues were being read");
        });
        return new FormattedCommand(command, json, format);
    }

    private FormattedCommand CreateSegments(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("segment-report");
        var top = NonNegative("--top", "List at most this many segments; 0 lists all.", 0);
        var skip = NonNegative("--skip", "Leave out this many segments first.", 0);
        var command = new Command("segments", "Show the segments of a dump's managed heap: what each holds, where its objects are, and the memory it has committed and reserved.")
        {
            dump, format, json, output, top, skip,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            var options = new SegmentOptions { Top = parse.GetValue(top), Skip = parse.GetValue(skip) };
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => SegmentReport.Read(session, options), Json.SegmentReport, MarkdownSegmentWriter.Write, report => report.Status, "the segments were being read");
        });
        return new FormattedCommand(command, json, format);
    }

    private FormattedCommand CreateExceptions(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("exception-list-report");
        var live = new Option<bool>("--live") { Description = "List only exceptions that are still live." };
        var type = new Option<string>("--type") { Description = "List only exceptions of this full type name, such as System.InvalidOperationException." };
        var top = NonNegative("--top", "List at most this many exceptions; 0 lists all.", ExceptionListOptions.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many exceptions first.", 0);
        var command = new Command("exceptions", "Show the exception objects on a dump's heap, live or garbage: their types, messages, where they were thrown and which thread is throwing them.")
        {
            dump, live, type, format, json, output, top, skip,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            var options = new ExceptionListOptions { LiveOnly = parse.GetValue(live), Type = parse.GetValue(type), Top = parse.GetValue(top), Skip = parse.GetValue(skip) };
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => ExceptionListReport.Read(session, options, _cancellationToken),
                Json.ExceptionListReport, MarkdownExceptionListWriter.Write, report => report.Status);
        });
        return new FormattedCommand(command, json, format);
    }

    // The --kind values, as the reports spell the kinds.
    private static Dictionary<string, GCHandleKind> HandleKinds { get; } = Enum.GetValues<GCHandleKind>()
        .Where(k => k != GCHandleKind.Unknown)
        .ToDictionary(k => System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(k.ToString()), StringComparer.Ordinal);

    private static (Option<string> Format, Option<bool> Json, Option<FileInfo?> Output) ReportOptions(string schema)
    {
        var format = new Option<string>("--format")
        {
            Description = $"Report format: markdown for people, json for programs (schema: dumpminer schema {schema}).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };
        return (format, json, output);
    }

    private static bool IsJson(ParseResult parse, Option<bool> json, Option<string> format) => parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat;

    private static void AddAll(Command command, Option[] options)
    {
        foreach (Option option in options)
        {
            command.Options.Add(option);
        }
    }
}
