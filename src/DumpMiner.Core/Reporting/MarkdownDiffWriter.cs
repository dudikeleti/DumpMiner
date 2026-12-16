// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Rules;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a diff report as Markdown, for people: the verdict, the dumps, and the types and owners that changed.</summary>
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
        WriteOwners(report, writer);
        writer.WriteLine();
        writer.WriteLine(string.Create(
            Invariant,
            $"Growing: rose in every interval by its share of {HeapFindings.Bytes(report.Thresholds.MinBytes)} or {HeapFindings.Count(report.Thresholds.MinCount)} objects, so by that much in all. Only live objects are counted. {report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}. Compared in {report.Timing.TotalMs:0} ms."));
    }

    private static void WriteTypes(DiffReport report, TextWriter writer)
    {
        TypeChanges types = report.Types;
        if (types.Items.Count == 0 && (types.Skip == 0 || types.Total == 0))
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine(Heading("Types that changed", types.Skip, types.Items.Count, types.Total, types.Truncated));
        if (types.Items.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("| Type | Growing | Objects | Bytes | Objects gained | Bytes gained |");
        writer.WriteLine("|---|---|---|---|---|---|");
        foreach (TypeChange type in report.Types.Items)
        {
            string counts = string.Join(" → ", type.Counts.Select(c => c is { } count ? HeapFindings.Count(count) : "-"));
            string bytes = string.Join(" → ", type.Bytes.Select(b => b is { } value ? HeapFindings.Bytes(value) : "-"));
            writer.WriteLine(string.Create(
                Invariant,
                $"| {Escape(type.Type)} | {(type.Growing ? "yes" : "no")} | {counts} | {bytes} | {HeapFindings.Count(type.CountDelta)} | {SignedBytes(type.BytesDelta)} |"));
        }
    }

    // A tree, as in the retained report: each owner under its parent when the parent is listed; an owner whose parent
    // is not listed starts a tree of its own and shows its whole chain.
    private static void WriteOwners(DiffReport report, TextWriter writer)
    {
        if (report.Owners is not { } owners || (owners.Items.Count == 0 && (owners.Skip == 0 || owners.Total == 0)))
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine(Heading("Owners that changed", owners.Skip, owners.Items.Count, owners.Total, owners.Truncated));
        if (owners.Items.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("Each owner keeps alive its own objects and those of the owners below it. Bytes in each dump, then what the owner gained.");
        writer.WriteLine();
        HashSet<string> listed = [.. owners.Items.Select(o => o.Signature)];
        ILookup<string, OwnerChange> children = owners.Items.Where(o => o.Parent is not null && listed.Contains(o.Parent)).ToLookup(o => o.Parent!, StringComparer.Ordinal);
        foreach (OwnerChange owner in owners.Items.Where(o => o.Parent is null || !listed.Contains(o.Parent)))
        {
            WriteOwner(owner, children, depth: 0, writer);
        }
    }

    private static void WriteOwner(OwnerChange owner, ILookup<string, OwnerChange> children, int depth, TextWriter writer)
    {
        string what = depth == 0
            ? $"{MarkdownRetainedWriter.RootName(owner.Root.Kind, owner.Root.Name)} > {string.Join(" > ", owner.Steps.Select(MarkdownRetainedWriter.Step))}"
            : MarkdownRetainedWriter.Step(owner.Steps[^1]);
        string bytes = string.Join(" → ", owner.Bytes.Select(b => b is { } value ? HeapFindings.Bytes(value) : "-"));
        writer.WriteLine(string.Create(
            Invariant,
            $"{new string(' ', depth * 2)}- {(owner.Growing ? "**growing** " : string.Empty)}{bytes} ({SignedBytes(owner.BytesDelta)}, {HeapFindings.Count(owner.CountDelta)} objects): {what}"));
        foreach (OwnerChange child in children[owner.Signature])
        {
            WriteOwner(child, children, depth + 1, writer);
        }
    }

    // "## Types that changed (the first 50 of 312)", or on a later page "(51 to 100 of 312)".
    private static string Heading(string what, int skip, int shown, int total, bool truncated) => (skip, shown) switch
    {
        (0, _) when !truncated => $"## {what}",
        (0, _) => string.Create(Invariant, $"## {what} (the first {shown:N0} of {total:N0})"),
        (_, 0) => string.Create(Invariant, $"## {what} ({total:N0}; none after the first {skip:N0})"),
        _ => string.Create(Invariant, $"## {what} ({skip + 1:N0} to {skip + shown:N0} of {total:N0})"),
    };

    private static string SignedBytes(long bytes) => bytes < 0 ? $"-{HeapFindings.Bytes(-bytes)}" : HeapFindings.Bytes(bytes);
}
