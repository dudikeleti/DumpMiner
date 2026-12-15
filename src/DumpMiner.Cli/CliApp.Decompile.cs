// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>decompile</c> command: C# of a method, a type, or a module written as a project.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateDecompile(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var target = new Argument<string>("target")
        {
            Description = "A method: its descriptor (methodDesc) or an address in its native code, as 0x followed by hexadecimal digits. A type: its full name, as Namespace.Type, Outer+Inner for a nested type and Name`1 for a generic one, optionally after Module.dll!. A method or a type by its metadata token after Module.dll!, such as App.dll!0x06000123 for a method or App.dll!0x02000011 for a type. A module: its file name, such as App.dll, with --project.",
        };
        var project = new Option<DirectoryInfo?>("--project")
        {
            Description = "Write the module the target names as a C# project into this new or empty folder, with the referenced assemblies it builds against.",
        };
        var format = new Option<string>("--format")
        {
            Description = "Report format: markdown for people, json for programs (schema: dumpminer schema decompile-report).",
            DefaultValueFactory = _ => Markdown,
        };
        format.AcceptOnlyFromAmong(Markdown, JsonFormat);
        var json = new Option<bool>("--json") { Description = "Same as --format json." };
        var output = new Option<FileInfo?>("--output", "-o") { Description = "Write the report to this file instead of standard output." };

        var command = new Command("decompile", "Decompile a method, a type, or a whole module of a dump into C#, from the module's image in the dump or the same build of its file.")
        {
            dump,
            target,
            project,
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
            string name = parse.GetRequiredValue(target);
            DirectoryInfo? folder = parse.GetValue(project);
            if (folder is not null && folder.Exists && folder.EnumerateFileSystemInfos().Any())
            {
                return Fail(ErrorCode.OutputNotWritable, $"The project folder {folder.FullName} is not empty.", "Give a new or empty folder.", asJson);
            }

            return ReadDump(
                parse.GetRequiredValue(dump),
                asJson,
                parse.GetValue(output),
                openOptions(parse),
                session => DecompileReport.Read(session, name, new DecompileOptions { ProjectFolder = folder?.FullName }, _cancellationToken),
                Json.DecompileReport,
                MarkdownDecompileWriter.Write,
                report => report.Status,
                "the code was being decompiled");
        });
        return new FormattedCommand(command, json, format);
    }
}
