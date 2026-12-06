// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Diff;
using DumpMiner.Rules;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a diff report as Markdown, for people: the verdict, the dumps, and the types that changed.</summary>
public static class MarkdownDiffWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(DiffReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine(string.Create(Invariant, $"# DumpMiner diff of {report.Dumps.Count} dumps"));
        writer.WriteLine();
        writer.WriteLine(Escape(report.Verdict.Text));
        writer.WriteLine();
        writer.WriteLine("| # | Dump | Process | Live objects | Live bytes |");
        writer.WriteLine("|---|---|---|---|---|");
        for (int i = 0; i < report.Dumps.Count; i++)
        {
            DiffDump dump = report.Dumps[i];
            string objects = dump.LiveObjects is { } count ? HeapFindings.Count(count) : "not compared";
            string bytes = dump.LiveBytes is { } live ? HeapFindings.Bytes(live) : string.Empty;
            writer.WriteLine(string.Create(Invariant, $"| {i + 1} | {Escape(Path.GetFileName(dump.Dump.Path))} | {dump.ProcessId?.ToString(Invariant) ?? "unknown"} | {objects} | {bytes} |"));
        }

        foreach (DiffDump dump in report.Dumps)
        {
            if (dump.Note is { } note)
            {
                writer.WriteLine();
                writer.WriteLine($"{Escape(Path.GetFileName(dump.Dump.Path))}: {Escape(note)}");
            }
        }

        WriteTypes(report, writer);
        writer.WriteLine();
        writer.WriteLine(string.Create(
            Invariant,
            $"Growing: rose in every interval by its share of {HeapFindings.Bytes(report.Thresholds.MinBytes)} or {HeapFindings.Count(report.Thresholds.MinCount)} objects, so by that much in all. Only live objects are counted. {report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}. Compared in {report.Timing.TotalMs:0} ms."));
    }

    private static void WriteTypes(DiffReport report, TextWriter writer)
    {
        if (report.Types.Items.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine(report.Types.Truncated
            ? string.Create(Invariant, $"## Types that changed (the first {report.Types.Items.Count} of {report.Types.Total})")
            : "## Types that changed");
        writer.WriteLine();
        writer.WriteLine("| Type | Growing | Objects | Bytes | Objects gained | Bytes gained |");
        writer.WriteLine("|---|---|---|---|---|---|");
        foreach (TypeChange type in report.Types.Items)
        {
            string counts = string.Join(" → ", type.Counts.Select(c => c is { } count ? HeapFindings.Count(count) : "-"));
            string bytes = string.Join(" → ", type.Bytes.Select(b => b is { } value ? HeapFindings.Bytes(value) : "-"));
            string bytesDelta = type.BytesDelta < 0 ? $"-{HeapFindings.Bytes(-type.BytesDelta)}" : HeapFindings.Bytes(type.BytesDelta);
            writer.WriteLine(string.Create(
                Invariant,
                $"| {Escape(type.Type)} | {(type.Growing ? "yes" : "no")} | {counts} | {bytes} | {HeapFindings.Count(type.CountDelta)} | {bytesDelta} |"));
        }
    }
}
