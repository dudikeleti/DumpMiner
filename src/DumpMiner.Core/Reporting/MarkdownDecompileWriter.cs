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

        if (report.ReadOnThisMachine.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## Read on this machine");
            writer.WriteLine();
            writer.WriteLine("| Assembly | Version | Why the module needs it | Forwards | File |");
            writer.WriteLine("| --- | --- | --- | --- | --- |");
            foreach (LocalAssembly assembly in report.ReadOnThisMachine)
            {
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {Escape(assembly.Name)} | {Escape(VersionText(assembly))} | {Escape(WhyText(assembly))} | {Escape(ForwardsText(assembly))} | {Escape(assembly.Path)} |"));
            }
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

    private static string VersionText(LocalAssembly assembly) =>
        assembly.Version is not { } version ? "unknown"
        : assembly.RequestedVersion is { } requested && requested != version ? $"{version}, where the reference asks for {requested}"
        : version;

    private static string WhyText(LocalAssembly assembly) =>
        assembly.Direct ? "the module references it"
        : assembly.ReferencedBy.Count > 0 ? $"referenced by {string.Join(", ", assembly.ReferencedBy)}"
        : "a reference the decompiler followed";

    private static string ForwardsText(LocalAssembly assembly) =>
        assembly.ForwardedTypes == 0 ? "none"
        : string.Create(CultureInfo.InvariantCulture, $"{assembly.ForwardedTypes:N0} {(assembly.ForwardedTypes == 1 ? "type" : "types")}, to {string.Join(", ", assembly.ForwardsTo)}{(assembly.ForwardedTypesUsed.Count > 0 ? $"; the module names {assembly.ForwardedTypesUsed.Count:N0} of them: {string.Join(", ", assembly.ForwardedTypesUsed.Select(static t => t.Type))}" : string.Empty)}");

    /// <summary>Where a module image or its metadata came from, in words.</summary>
    internal static string SourceText(ModuleFileSource source) => source switch
    {
        ModuleFileSource.Dump => "the dump",
        ModuleFileSource.LocalFile => "the module's file on this machine (the dump lacks part of it)",
        ModuleFileSource.ProgramFolder => "the module's file in the program's folder (the dump lacks part of it)",
        ModuleFileSource.SymbolCache => "the symbol cache (the dump lacks part of it)",
        ModuleFileSource.SymbolServer => "a symbol server (the dump lacks part of it)",
        _ => "an unknown place",
    };
}
