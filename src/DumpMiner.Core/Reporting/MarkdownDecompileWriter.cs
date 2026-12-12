// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Modules;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a decompile report as Markdown, for people: what was decompiled and from where, then the C# code or the project written.</summary>
public static class MarkdownDecompileWriter
{
    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(DecompileReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine(report.Item is { } item
            ? $"# {Escape(item.Kind switch
            {
                CodeItemKind.Method => item.Method?.Signature ?? item.Name,
                CodeItemKind.Module => item.Module,
                _ => item.Name,
            })}"
            : $"# {Escape(report.Target)} in {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Item is { } found)
        {
            string kind = Words(found.Kind);
            writer.WriteLine($"- {char.ToUpperInvariant(kind[0])}{kind[1..]} of {Escape(found.Module)}{(found.MetadataToken is { } token ? $", metadata token {token}" : string.Empty)}{(found.Method?.MethodDesc is { } md ? $", method descriptor {md}" : string.Empty)}");
        }

        if (report.Source is { } source)
        {
            writer.WriteLine($"- Image: read from {SourceText(source)}");
        }

        writer.WriteLine($"- Decompiler: {Escape(report.Decompiler.Name)} {Escape(report.Decompiler.Version)}");
        if (report.WithheldStrings > 0)
        {
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"- String literals withheld: {report.WithheldStrings:N0}"));
        }

        foreach (string note in report.Notes)
        {
            writer.WriteLine($"- {Escape(note)}");
        }

        if (report.Project is { } project)
        {
            writer.WriteLine();
            writer.WriteLine("## Project");
            writer.WriteLine();
            writer.WriteLine($"- Folder: {Escape(project.Folder)}");
            writer.WriteLine($"- Project file: {Escape(project.ProjectFile)}");
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"- Files: {project.Files.Count:N0}, {project.Files.Count(static f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)):N0} of them C#"));
        }

        if (report.Code is { } code)
        {
            string text = Visible(code.TrimEnd('\n'));
            string fence = Fence(text);
            writer.WriteLine();
            writer.WriteLine("## C#");
            writer.WriteLine();
            writer.WriteLine($"{fence}csharp");
            writer.WriteLine(text);
            writer.WriteLine(fence);
        }

        writer.WriteLine();
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.");
    }

    /// <summary>Where a module image or its metadata came from, in words.</summary>
    internal static string SourceText(ModuleFileSource source) => source switch
    {
        ModuleFileSource.Dump => "the dump",
        ModuleFileSource.LocalFile => "the module's file on this machine (the dump lacks part of it)",
        ModuleFileSource.SymbolCache => "the symbol cache (the dump lacks part of it)",
        ModuleFileSource.SymbolServer => "a symbol server (the dump lacks part of it)",
        _ => "an unknown place",
    };
}
