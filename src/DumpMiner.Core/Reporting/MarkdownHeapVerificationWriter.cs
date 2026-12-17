// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a heap verification report as Markdown, for people: the corruptions found, as SOS's <c>verifyheap</c> prints them.</summary>
public static class MarkdownHeapVerificationWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(HeapVerificationReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# Heap check of {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Reason(report, reason)}" : string.Empty)}");
        if (report.Corruptions is not { } corruptions)
        {
            return;
        }

        writer.WriteLine(string.Create(Invariant, $"- Checked: {report.Objects:N0} objects, free space included, in {report.Segments:N0} segments or regions; {report.SyncBlocks:N0} sync blocks, read through {Words(report.SyncBlockSource ?? SyncBlockSource.Unknown)}"));
        writer.WriteLine();
        writer.WriteLine(corruptions.Total switch
        {
            0 => "No heap corruption found.",
            1 => "1 corruption found.",
            var total => string.Create(Invariant, $"{total:N0} corruptions found{(corruptions.Items.Count < total ? $"; {corruptions.Items.Count:N0} from corruption {corruptions.Skip + 1:N0} listed" : string.Empty)}."),
        });
        if (corruptions.Items.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("| Object | Type | Kind | Offset | Value | Sync block indexes | Part | Segment |");
        writer.WriteLine("| --- | --- | --- | ---: | --- | --- | --- | --- |");
        foreach (HeapCorruption c in corruptions.Items)
        {
            string indexes = c.HeaderIndex is null && c.TableIndex is null && c.Kind is not (HeapCorruptionKind.SyncBlockMismatch or HeapCorruptionKind.SyncBlockZero)
                ? string.Empty
                : $"header {c.HeaderIndex?.ToString(Invariant) ?? "none"}, table {c.TableIndex?.ToString(Invariant) ?? "none"}";
            string offset = c.Offset < 0 ? string.Create(Invariant, $"-0x{-c.Offset:x}") : string.Create(Invariant, $"0x{c.Offset:x}");
            writer.WriteLine($"| {c.Address} | {Escape(c.Type ?? "not known")} | {Words(c.Kind)} | {offset} | {c.Value ?? "not read"} | {indexes} | {(c.Generation is { } part ? Words(part) : "not known")} | {c.Segment ?? "none"} |");
        }
    }

    // A dump written during a garbage collection holds the whole heap, but a walk of it can miss objects, so it is not
    // checked: "heap not in dump" would send the reader to capture a bigger dump, which cannot help.
    private static string Reason(HeapVerificationReport report, OutcomeReason reason) =>
        reason == OutcomeReason.HeapNotInDump && HeapState.Of(report.Dump) is { Coverage: 1, Walkable: false } heap
            ? $"not checked because {heap.Explain(reason)}"
            : Words(reason);
}
