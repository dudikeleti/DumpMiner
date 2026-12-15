// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>metadata</c> command: what a module defines and references, or one type's members.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateMetadata(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var target = new Argument<string>("target")
        {
            Description = "A module: its file name, such as App.dll. A type: its full name, as Namespace.Type, Outer+Inner for a nested type and Name`1 for a generic one, or its metadata token, optionally after Module.dll!.",
        };
        var top = NonNegative("--top", "List at most this many types of a module, or members of a type; 0 lists all.", MetadataReport.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many of the module's types, or of the type's members, first.", 0);
        var name = new Option<string?>("--name") { Description = "List only the module's types whose full name contains this text, ignoring case." };
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema metadata-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };

        var command = new Command("metadata", "Show what a module of a dump defines and references, or one type's members with their tokens, declarations and attributes.")
        {
            dump,
            target,
            top,
            skip,
            name,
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
            bool asJson = parse.GetValue(json) || parse.GetRequiredValue(format) == JsonFormat;
            string text = parse.GetRequiredValue(target);
            // The target is a module or a type, and the page is of what it lists: the module's types or the type's members.
            var options = new MetadataOptions
            {
                Top = parse.GetRequiredValue(top),
                Skip = parse.GetValue(skip),
                MemberTop = parse.GetRequiredValue(top),
                MemberSkip = parse.GetValue(skip),
                Name = parse.GetValue(name),
            };
            return ReadDump(
                parse.GetRequiredValue(dump),
                asJson,
                parse.GetValue(output),
                openOptions(parse),
                session => MetadataReport.Read(session, text, options, _cancellationToken),
                Json.MetadataReport,
                MarkdownMetadataWriter.Write,
                report => report.Status,
                "the metadata was being read");
        });
        return new FormattedCommand(command, json, format);
    }
}
