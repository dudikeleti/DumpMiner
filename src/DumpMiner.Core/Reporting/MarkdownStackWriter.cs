// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a stack report as Markdown, for people: the thread, its frames in a table, then what each frame keeps alive.</summary>
public static class MarkdownStackWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(StackReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine(report.Thread is { } thread
            ? string.Create(Invariant, $"# Stack of thread {thread.ManagedThreadId} (OS 0x{thread.OSThreadId:x})")
            : $"# Stack in {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Thread is { } read)
        {
            List<string> roles = [read.IsAlive ? "running" : "ended"];
            if (read.IsFinalizer)
            {
                roles.Add("the finalizer thread");
            }

            if (read.IsGc)
            {
                roles.Add("a garbage collector thread");
            }

            string bounds = read is { StackBase: { } stackBase, StackLimit: { } stackLimit }
                ? $"stack {stackLimit} to {stackBase}"
                : "stack bounds not recorded in the dump";
            writer.WriteLine($"- Thread: {string.Join(", ", roles)}, native thread object {read.Address}, {bounds}");
            if (read.CurrentException is { } exception)
            {
                writer.WriteLine($"- Current exception: {exception.Address} ({Escape(exception.Type)})");
            }
        }

        if (report.Frames is not { } frames)
        {
            WriteFooter(report, writer);
            return;
        }

        writer.WriteLine();
        string shown = frames.Items.Count == frames.Total
            ? string.Empty
            : frames.Items.Count == 0 ? ", none shown" : string.Create(Invariant, $", {frames.Items[0].Index:N0} to {frames.Items[^1].Index:N0} shown");
        writer.WriteLine(string.Create(Invariant, $"{frames.Total:N0} {(frames.Total == 1 ? "frame" : "frames")}, innermost first{shown}."));
        if (frames.Items.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("| # | Frame | Stack pointer | IL offset | Source |");
            writer.WriteLine("| ---: | --- | --- | --- | --- |");
            foreach (ThreadFrame frame in frames.Items)
            {
                string name = frame.Kind == FrameKind.Runtime
                    ? $"[{Escape(frame.Name)}]"
                    : $"{Escape(frame.Name)}{(frame.Module is { } module ? $" ({Escape(module)})" : string.Empty)}";
                writer.WriteLine(string.Create(Invariant, $"| {frame.Index:N0} | {name} | {frame.StackPointer} | {IlText(frame)} | {SourceText(frame)} |"));
            }
        }

        if (report.RootsNote is { } note)
        {
            writer.WriteLine();
            writer.WriteLine(note switch
            {
                StackRootsNote.ExceptionDispatch => "The objects the frames keep alive were not read: the thread is throwing an exception, and this runtime's data access library crashes the process that reads them for such a thread.",
                StackRootsNote.NoThreadContext => "The stack was not walked: the dump holds no registers for this thread.",
                _ => $"The objects the frames keep alive were not read: {Words(note)}.",
            });
        }

        ThreadFrame[] holding = [.. frames.Items.Where(f => f.Roots is { Count: > 0 })];
        if (holding.Length > 0)
        {
            writer.WriteLine();
            writer.WriteLine("Objects the frames keep alive:");
            foreach (ThreadFrame frame in holding)
            {
                writer.WriteLine();
                writer.WriteLine(string.Create(Invariant, $"- Frame {frame.Index:N0}, {Escape(frame.Name)}:"));
                foreach (StackRoot root in frame.Roots!)
                {
                    writer.WriteLine($"  - {RootText(root)}");
                }
            }
        }

        WriteFooter(report, writer);
    }

    private static void WriteFooter(StackReport report, TextWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.");
    }

    // "IL_002a", "prolog", "no IL map", "IL map not read", "other code version".
    private static string IlText(ThreadFrame frame) => frame switch
    {
        { IlOffset: { } offset } => string.Create(Invariant, $"IL_{offset:x4}"),
        { IlOffsetNote: IlOffsetNote.NoMap } => "no IL map",
        { IlOffsetNote: IlOffsetNote.MapNotRead } => "IL map not read",
        { IlOffsetNote: IlOffsetNote.OtherCode } => "other code version",
        { IlOffsetNote: { } note } => Words(note),
        _ => string.Empty,
    };

    private static string SourceText(ThreadFrame frame) => frame switch
    {
        { Source: { } source } => string.Create(Invariant, $"{Escape(source.File)}:{source.Line}"),
        { SourceNote: SourceNote.NoPdb } => "no PDB",
        { SourceNote: SourceNote.PdbNotFound } => "PDB not found",
        { SourceNote: SourceNote.WindowsPdb } => "Windows PDB, not read",
        { SourceNote: SourceNote.NoSequencePoint } => "no source line",
        { SourceNote: SourceNote.NoIlOffset } => "IL offset unknown",
        { SourceNote: { } note } => Words(note),
        _ => string.Empty,
    };

    // "0x7f12 (Shop.Order) in slot 0x7ffe10 (rbp-0x90), pinned".
    private static string RootText(StackRoot root)
    {
        string target = root.Target is { } obj ? $"{obj.Address} ({Escape(obj.Type)})" : "not a valid object";
        string where = (root.Slot, root.Register) switch
        {
            ({ } slot, { } register) => $" in slot {slot} ({register})",
            ({ } slot, null) => $" in slot {slot}",
            (null, { } register) => $" in register {register}",
            _ => string.Empty,
        };
        string kind = (root.Interior, root.Pinned) switch
        {
            (true, true) => ", inside the object, pinned",
            (true, false) => ", inside the object",
            (false, true) => ", pinned",
            _ => string.Empty,
        };
        return target + where + kind;
    }
}
