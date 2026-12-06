// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Memory;
using static DumpMiner.Reporting.Markdown;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Reporting;

/// <summary>Writes a memory report as Markdown, for people: the totals, then a table of the categories and their parts.</summary>
public static class MarkdownMemoryWriter
{
    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(MemoryReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# Memory of {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        MemoryTotals totals = report.Totals;
        writer.WriteLine($"- Committed: {Size(totals.CommittedBytes)}, of which private: {Size(totals.PrivateBytes)}");
        if (totals.ReservedBytes is { } reserved)
        {
            writer.WriteLine($"- Reserved, not committed: {Bytes((long)reserved)}");
        }

        if (totals.ResidentBytes is { } resident)
        {
            writer.WriteLine($"- Resident (working set): {Bytes((long)resident)}");
        }

        if (report.ProcessCounters?.PrivateBytes is { } counted)
        {
            writer.WriteLine($"- Private bytes the operating system counted: {Bytes((long)counted)}");
        }

        writer.WriteLine($"- Described by: {Words(report.Source)}");
        if (report.Note is { } note)
        {
            writer.WriteLine();
            writer.WriteLine($"**Partial:** {Escape(note)}");
        }

        writer.WriteLine();
        writer.WriteLine("| Category | Size | Share | Notes |");
        writer.WriteLine("|---|---:|---:|---|");
        foreach (MemoryCategoryNode category in report.Categories)
        {
            WriteRow(category, totals.CommittedBytes, depth: 0, writer);
        }
    }

    private static void WriteRow(MemoryCategoryNode node, ulong? total, int depth, TextWriter writer)
    {
        string name = string.Concat(Enumerable.Repeat("&nbsp;&nbsp;", depth * 2)) + Words(node.Category);
        string share = node.Bytes is { } bytes && total is > 0 ? string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(bytes * 1000.0 / total.Value) / 10:0.0}%") : "";
        List<string> notes = [];
        if (node.Count is { } count)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"{count} {(node.Category == MemoryCategory.Stacks ? "threads" : "modules")}"));
        }

        if (node.FreeBytes is { } free)
        {
            notes.Add($"{Bytes((long)free)} free space between objects");
        }

        if (node.WrittenBytes is { } written)
        {
            notes.Add($"{Bytes((long)written)} in pages that hold data");
        }

        if (node.MissingBytes is > 0 and var missing)
        {
            notes.Add($"{Bytes((long)missing)} in pages the dump lacks");
        }

        writer.WriteLine($"| {name} | {Size(node.Bytes)} | {share} | {string.Join("; ", notes)} |");
        foreach (MemoryCategoryNode child in node.Children)
        {
            WriteRow(child, total, depth + 1, writer);
        }
    }

    private static string Size(ulong? bytes) => bytes is { } value ? Bytes((long)value) : "unknown";
}
