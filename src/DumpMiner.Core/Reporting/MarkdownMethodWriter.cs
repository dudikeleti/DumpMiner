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
            if (report.Code.Count > 0)
            {
                WriteCodeRecords(report, writer);
            }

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
            writer.WriteLine($"- Body header: {Words(il.Header.Format)}, `{il.Header.Bytes}`");
            if (Whose(il, report.ModuleIL is not null) is { } whose)
            {
                writer.WriteLine($"- Whose IL: {whose}");
            }

            if (il.MetadataSource is null)
            {
                writer.WriteLine("- Names: the module's metadata could not be read, so tokens stand for the names.");
            }
            else if (il.MetadataChange == MetadataChange.Read)
            {
                writer.WriteLine("- Names: from the module's metadata as the runtime changed it while the program ran, read from the dump: something added to it, as a profiler adds the references and strings its IL uses.");
            }
            else if (il.MetadataNote is { } metadataNote)
            {
                writer.WriteLine($"- Names: {Escape(metadataNote)}");
            }

            if (report.ILCheck is null && report.ILCheckNote is { } checkNote)
            {
                writer.WriteLine($"- IL check: {Escape(checkNote)}");
            }

            WriteLocals(il, writer);
            WriteInstructions(il, "IL", writer);
            WriteClauses(il, writer);
            if (report.ILCheck is { } check)
            {
                WriteCheck(check, writer);
            }

            if (report.ModuleIL is { } moduleIL)
            {
                WriteInstructions(moduleIL, "IL the module defines", writer);
            }
        }
        else if (report.ILNote is { } note)
        {
            writer.WriteLine($"- IL: {Escape(note)}");
            if (report.ILCheck is { } check)
            {
                WriteCheck(check, writer);
            }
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

        WriteNativeClauses(report, writer);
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
        if (il.LocalSignature is { } token)
        {
            writer.WriteLine($"Their signature is {token}{(il.LocalSignatureBytes is { } bytes ? $": `{bytes}`" : string.Empty)}.");
            writer.WriteLine();
        }

        writer.WriteLine("| Index | Type | Bytes |");
        writer.WriteLine("| ---: | --- | --- |");
        foreach (LocalVariable local in il.Locals)
        {
            writer.WriteLine(string.Create(Invariant, $"| {local.Index} | {Escape(local.Type)}{(local.Pinned ? " (pinned)" : string.Empty)} | `{local.Bytes}` |"));
        }
    }

    // Whose IL the runtime compiles the method from, when it is not plainly the module's.
    private static string? Whose(MethodIL il, bool moduleListed) => il.Origin switch
    {
        MethodILOrigin.Profiler => $"a profiler replaced the module's IL with this body (SetILFunctionBody){(moduleListed ? "; the module's own is under \"IL the module defines\"" : string.Empty)}.{Also(il)}",
        MethodILOrigin.Rejit when moduleListed => string.Create(Invariant, $"ReJIT version {il.RejitId}, whose IL a profiler gave it after the method was compiled; the module's own is under \"IL the module defines\"."),
        MethodILOrigin.Rejit => string.Create(Invariant, $"ReJIT version {il.RejitId}.{Also(il)}"),
        null => il.OriginNote is { } why ? Escape(why) : null,
        _ => null,
    };

    private static string Also(MethodIL il) => il.OriginNote is { } note ? $" {Escape(note)}" : string.Empty;

    // What the check of the IL found: the problems the runtime meets, by offset, then how much is only unverifiable.
    private static void WriteCheck(ILCheck check, TextWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine("## IL check");
        writer.WriteLine();
        ILProblem[] met = [.. check.Problems.Where(static p => p.Effect != ILProblemEffect.Unverifiable)];
        ILProblem[] unverifiable = [.. check.Problems.Where(static p => p.Effect == ILProblemEffect.Unverifiable)];
        if (met.Length == 0)
        {
            writer.WriteLine("No problem the runtime meets.");
        }
        else
        {
            writer.WriteLine("| Where | What the runtime does | Problem | Found | Expected |");
            writer.WriteLine("| --- | --- | --- | --- | --- |");
            foreach (ILProblem problem in met)
            {
                writer.WriteLine($"| {(problem.Offset is { } offset ? ILDecoder.Label(offset) : "body")} | {Effect(problem)} | {Escape(problem.Message)} `{problem.Code}`{(problem.Token is { } token ? $" ({token})" : string.Empty)} | {Escape(problem.Found ?? string.Empty)} | {Escape(problem.Expected ?? string.Empty)} |");
            }
        }

        if (unverifiable.Length > 0)
        {
            writer.WriteLine();
            string where = string.Join(", ", unverifiable.Select(static p => p.Offset is { } offset ? $"{ILDecoder.Label(offset)} {p.Code}" : p.Code).Take(8));
            writer.WriteLine(string.Create(Invariant, $"Unverifiable but legal, as compilers emit for unsafe code, run as written: {unverifiable.Length:N0} ({where}{(unverifiable.Length > 8 ? ", ..." : string.Empty)})."));
        }

        if (check.Limits is { } limits)
        {
            writer.WriteLine();
            writer.WriteLine($"Not checked: {Escape(limits)}");
        }
    }

    private static string Effect(ILProblem problem) => problem.Effect switch
    {
        ILProblemEffect.Rejected => $"rejects the method: calling it throws {problem.Exception ?? "an exception"}",
        ILProblemEffect.Unresolved => $"cannot resolve it: compiling the method throws {problem.Exception ?? "a missing member exception"}",
        ILProblemEffect.Throws => $"throws {problem.Exception ?? "an exception"} when the instruction runs",
        ILProblemEffect.TypeUnsafe => "compiles it as written: the code reads or writes memory as a type it is not",
        _ => Words(problem.Effect),
    };

    // The instructions as IL assembly lists them, inside the blocks of their exception clauses.
    private static void WriteInstructions(MethodIL il, string heading, TextWriter writer)
    {
        var listing = new StringBuilder();
        Stack<(int End, string Close)> open = [];
        ILBlock[] blocks = ILBlock.Of(il.ExceptionClauses);
        void Line(string text) => listing.Append(' ', open.Count * 2).Append(text).Append('\n');
        foreach (ILInstruction instruction in il.Instructions)
        {
            while (open.TryPeek(out var block) && block.End <= instruction.Offset)
            {
                open.Pop();
                Line(block.Close);
            }

            foreach (ILBlock block in blocks.Where(b => b.Start == instruction.Offset))
            {
                Line(block.Open);
                open.Push((block.End, block.Close));
            }

            Line($"{ILDecoder.Label(instruction.Offset)}: {instruction.OpCode}{(instruction.Operand is { } operand ? $" {operand}" : string.Empty)}");
        }

        while (open.TryPop(out var block))
        {
            Line(block.Close);
        }

        string text = Visible(listing.ToString().TrimEnd('\n'));
        string fence = Fence(text);
        writer.WriteLine();
        writer.WriteLine($"## {heading}");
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

    // The header, versions and native clauses the runtime keeps of the code, or why each was not read.
    private static void WriteCodeRecords(MethodReport report, TextWriter writer)
    {
        if (report.CodeHeader is { } header)
        {
            // The compiled line above says whether the code was made ahead of time, the versions below its tier.
            string madeBy = header.MadeBy == NativeCodeMaker.Interpreter ? "made by the interpreter, " : string.Empty;
            writer.WriteLine($"- Code header: {madeBy}GC information at {header.GCInfo}");
            if (header.StopPoints is { } stops)
            {
                string safePoints = stops.SafePoints.Count == 0
                    ? "no safe point"
                    : string.Create(Invariant, $"{stops.SafePoints.Count:N0} safe {(stops.SafePoints.Count == 1 ? "point" : "points")}, the returns of calls ({string.Join(", ", stops.SafePoints)})");
                string ranges = stops.InterruptibleRanges.Count == 0
                    ? "no interruptible range"
                    : string.Create(Invariant, $"{stops.InterruptibleRanges.Count:N0} interruptible {(stops.InterruptibleRanges.Count == 1 ? "range" : "ranges")} ({string.Join(", ", stops.InterruptibleRanges.Select(r => $"from {r.Start} up to {r.End}"))})");
                writer.WriteLine($"- Where a garbage collection can stop it: {safePoints}; {ranges}");
            }
            else if (header.StopPointsNote is { } stopsNote)
            {
                writer.WriteLine($"- Where a garbage collection can stop it: {Escape(stopsNote)}");
            }
        }
        else if (report.CodeHeaderNote is { } headerNote)
        {
            writer.WriteLine($"- Code header: {Escape(headerNote)}");
        }

        if (report.CodeVersions is { Count: > 0 } versions)
        {
            writer.WriteLine($"- Versions of native code: {string.Join("; ", versions.Select(Version))}");
        }
        else if (report.CodeVersionsNote is { } versionsNote)
        {
            writer.WriteLine($"- Versions of native code: {Escape(versionsNote)}");
        }

        if (report.NativeExceptionClausesNote is { } clausesNote)
        {
            writer.WriteLine($"- Native exception clauses: {Escape(clausesNote)}");
        }
    }

    private static void WriteNativeClauses(MethodReport report, TextWriter writer)
    {
        if (report.NativeExceptionClauses is not { Count: > 0 } clauses)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("## Native exception clauses");
        writer.WriteLine();
        writer.WriteLine("| # | Kind | Protected | Handler | Handles |");
        writer.WriteLine("| ---: | --- | --- | --- | --- |");
        foreach ((NativeExceptionClause clause, int index) in clauses.Select(static (c, i) => (c, i)))
        {
            string handles = clause switch
            {
                { CatchesAll: true } => "every exception",
                { CatchType: { } type } => Escape(type),
                { FilterStart: { } filter } => $"what the filter at {filter} accepts",
                _ => string.Empty,
            };
            writer.WriteLine(string.Create(Invariant, $"| {index} | {Words(clause.Kind)}{(clause.Duplicate ? " (copy)" : string.Empty)} | {clause.TryStart} to {clause.TryEnd} | {clause.HandlerStart} to {clause.HandlerEnd} | {handles} |"));
        }

        if (clauses.Any(static c => c.Duplicate))
        {
            writer.WriteLine();
            writer.WriteLine("A copy lists a clause again for code the JIT compiler compiled apart: a handler compiled as a funclet, or a finally copied into the protected code.");
        }
    }

    private static string Version(CodeVersion version)
    {
        string size = version.SizeBytes is { } bytes ? string.Create(Invariant, $", {bytes:N0} bytes") : string.Empty;
        string current = version.Current ? ", the code the runtime calls now" : string.Empty;
        string holds = version.HoldsAddress ? ", holds the address" : string.Empty;
        return $"{(version.Tier is { } tier ? Words(tier) : "a tier the runtime does not name")} at {version.Start}{size}{current}{holds}";
    }

    private static string Range(int offset, int length) => $"{ILDecoder.Label(offset)} to {ILDecoder.Label(offset + length)}";

    private static string Region(CodeRegion region) => string.Create(Invariant, $"{Words(region.Kind)} at {region.Start}, {region.SizeBytes:N0} bytes");

    private static string Source(ModuleFileSource source) => source switch
    {
        ModuleFileSource.Dump => "the dump",
        ModuleFileSource.LocalFile => "the module's file on this machine (the dump lacks it)",
        ModuleFileSource.ProgramFolder => "the module's file in the program's folder (the dump lacks it)",
        ModuleFileSource.SymbolCache => "the symbol cache (the dump lacks it)",
        ModuleFileSource.SymbolServer => "a symbol server (the dump lacks it)",
        _ => "an unknown place",
    };
}
