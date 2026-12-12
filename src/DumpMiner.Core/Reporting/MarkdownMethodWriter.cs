// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Modules;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>
/// Writes a method report as Markdown, for people: the method and its code, then its local variables, IL, exception
/// clauses, IL-to-native map and native instructions.
/// </summary>
public static class MarkdownMethodWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(MethodReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine(report.Method is { } method
            ? $"# {Escape(method.Signature ?? method.Name)}"
            : $"# Method at {report.Address} in {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Method is { } found)
        {
            string by = report.FoundBy == MethodFoundBy.MethodDesc ? "its method descriptor" : "an address in its native code";
            writer.WriteLine($"- Found by: {report.Address}, {by}");
            writer.WriteLine($"- Module: {Escape(found.Module ?? "unknown")}, metadata token {found.MetadataToken ?? "unknown"}, method descriptor {found.MethodDesc ?? "unknown"}");
            writer.WriteLine($"- Compiled: {report.Compilation switch
            {
                MethodCompilation.Jit => "by the JIT compiler while the process ran",
                MethodCompilation.AheadOfTime => "ahead of time (ReadyToRun or NGen)",
                _ => "not compiled",
            }}");
            string regions = string.Join(", ", report.Code.Select(Region));
            writer.WriteLine($"- Native code: {(report.CodeNote is { } codeNote ? $"{regions}{(regions.Length > 0 ? ". " : string.Empty)}{Escape(codeNote)}" : regions)}");
            if (report.ILToNativeNote is { } mapNote)
            {
                writer.WriteLine($"- IL to native code: {Escape(mapNote)}");
            }

            if (report.Disassembly is null && report.Code.Count > 0 && report.DisassemblyNote is { } why)
            {
                writer.WriteLine($"- Native instructions: {Escape(why)}");
            }
        }

        if (report.IL is { } il)
        {
            writer.WriteLine(string.Create(Invariant, $"- IL: {il.SizeBytes:N0} bytes at {il.Address}, max stack {il.MaxStack}{(il.InitLocals ? ", locals zeroed" : string.Empty)}, read from {Source(il.Source)}"));
            if (il.MetadataSource is null)
            {
                writer.WriteLine("- Names: the module's metadata could not be read, so tokens stand for the names.");
            }

            WriteLocals(il, writer);
            WriteInstructions(il, writer);
            WriteClauses(il, writer);
        }
        else if (report.ILNote is { } note)
        {
            writer.WriteLine($"- IL: {Escape(note)}");
        }

        if (report.ILToNative.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## IL to native code");
            writer.WriteLine();
            writer.WriteLine("| IL | Native code |");
            writer.WriteLine("| --- | --- |");
            foreach (ILToNative entry in report.ILToNative)
            {
                string il2 = entry.ILOffset is { } offset ? ILDecoder.Label(offset) : Words(entry.Kind);
                writer.WriteLine($"| {il2} | {entry.Start} to {entry.End} |");
            }
        }

        if (report.Disassembly is { } disassembly)
        {
            WriteDisassembly(report, disassembly, writer);
        }

        writer.WriteLine();
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.");
    }

    /// <summary>
    /// Writes the native instructions with the IL offset each range of them came from, as a comment line where the range
    /// starts, and what each call or jump out of the method reaches, as a comment after it.
    /// </summary>
    private static void WriteDisassembly(MethodReport report, MethodDisassembly disassembly, TextWriter writer)
    {
        Dictionary<string, string> starts = report.ILToNative
            .Where(static e => e.Start != e.End)
            .GroupBy(static e => e.Start, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => string.Join(", ", g.Select(static e => e.ILOffset is { } offset ? ILDecoder.Label(offset) : Words(e.Kind))), StringComparer.Ordinal);
        foreach (CodeRegion region in report.Code.Where(static r => r.Kind == CodeRegionKind.Cold))
        {
            starts[region.Start] = starts.TryGetValue(region.Start, out string? label) ? $"cold part, {label}" : "cold part";
        }

        int bytesWidth = disassembly.Instructions.Count == 0 ? 0 : disassembly.Instructions.Max(static i => i.Bytes.Length);
        int textWidth = disassembly.Instructions.Count == 0 ? 0 : disassembly.Instructions.Where(static i => i.Target is not null).Select(static i => i.Text.Length).DefaultIfEmpty(0).Max();
        var listing = new StringBuilder();
        foreach (NativeInstruction instruction in disassembly.Instructions)
        {
            if (starts.TryGetValue(instruction.Address, out string? label))
            {
                listing.Append("; ").Append(label).Append('\n');
            }

            listing.Append(instruction.Address).Append("  ").Append(instruction.Bytes.PadRight(bytesWidth)).Append("  ");
            if (instruction.Target is { } target)
            {
                listing.Append(instruction.Text.PadRight(textWidth)).Append("  ; ").Append(Reached(target));
            }
            else
            {
                listing.Append(instruction.Text);
            }

            listing.Append('\n');
        }

        string text = Visible(listing.ToString().TrimEnd('\n'));
        string fence = Fence(text);
        writer.WriteLine();
        writer.WriteLine($"## Native code ({disassembly.Architecture})");
        writer.WriteLine();
        if (disassembly.Source != ModuleFileSource.Dump)
        {
            writer.WriteLine($"Read from {Source(disassembly.Source)}.");
            writer.WriteLine();
        }

        writer.WriteLine(fence);
        writer.WriteLine(text);
        writer.WriteLine(fence);
    }

    private static string Reached(CallTarget target)
    {
        string via = target.ThroughStub ? " (through a stub)" : string.Empty;
        return target switch
        {
            { Method: { } method } => $"{method.Signature ?? method.Name}{via}",
            { Helper: { } helper } => $"JIT helper {helper}{via}",
            { Address: null, Cell: { } cell } => $"through {cell}, which the dump lacks",
            _ => "not a method DumpMiner can name",
        };
    }

    private static void WriteLocals(MethodIL il, TextWriter writer)
    {
        if (il.Locals.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("## Local variables");
        writer.WriteLine();
        writer.WriteLine("| Index | Type |");
        writer.WriteLine("| ---: | --- |");
        foreach (LocalVariable local in il.Locals)
        {
            writer.WriteLine(string.Create(Invariant, $"| {local.Index} | {Escape(local.Type)}{(local.Pinned ? " (pinned)" : string.Empty)} |"));
        }
    }

    private static void WriteInstructions(MethodIL il, TextWriter writer)
    {
        var listing = new StringBuilder();
        foreach (ILInstruction instruction in il.Instructions)
        {
            listing.Append(ILDecoder.Label(instruction.Offset)).Append(": ").Append(instruction.OpCode);
            if (instruction.Operand is { } operand)
            {
                listing.Append(' ').Append(operand);
            }

            listing.Append('\n');
        }

        string text = Visible(listing.ToString().TrimEnd('\n'));
        string fence = Fence(text);
        writer.WriteLine();
        writer.WriteLine("## IL");
        writer.WriteLine();
        writer.WriteLine(fence);
        writer.WriteLine(text);
        writer.WriteLine(fence);
    }

    private static void WriteClauses(MethodIL il, TextWriter writer)
    {
        if (il.ExceptionClauses.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("## Exception clauses");
        writer.WriteLine();
        writer.WriteLine("| Kind | Protected | Handler | Handles |");
        writer.WriteLine("| --- | --- | --- | --- |");
        foreach (ExceptionClause clause in il.ExceptionClauses)
        {
            string handles = clause switch
            {
                { CatchType: { } type } => Escape(type),
                { FilterOffset: { } filter } => $"what the filter at {ILDecoder.Label(filter)} accepts",
                _ => string.Empty,
            };
            writer.WriteLine($"| {Words(clause.Kind)} | {Range(clause.TryOffset, clause.TryLength)} | {Range(clause.HandlerOffset, clause.HandlerLength)} | {handles} |");
        }
    }

    private static string Range(int offset, int length) => $"{ILDecoder.Label(offset)} to {ILDecoder.Label(offset + length)}";

    private static string Region(CodeRegion region) => string.Create(Invariant, $"{Words(region.Kind)} at {region.Start}, {region.SizeBytes:N0} bytes");

    private static string Source(ModuleFileSource source) => source switch
    {
        ModuleFileSource.Dump => "the dump",
        ModuleFileSource.LocalFile => "the module's file on this machine (the dump lacks it)",
        ModuleFileSource.SymbolCache => "the symbol cache (the dump lacks it)",
        ModuleFileSource.SymbolServer => "a symbol server (the dump lacks it)",
        _ => "an unknown place",
    };
}
