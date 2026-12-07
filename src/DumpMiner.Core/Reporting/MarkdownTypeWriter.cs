// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Rules;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a type report as Markdown, for people: a table of the types whose live objects take the most bytes.</summary>
public static class MarkdownTypeWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(TypeReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# Live objects of {Escape(Path.GetFileName(report.Dump.Path))} by type");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Heap is { } heap)
        {
            writer.WriteLine(string.Create(Invariant, $"- Live heap: {heap.LiveObjects:N0} objects of {heap.TypeCount:N0} types, {HeapFindings.Bytes(heap.LiveBytes)} ({heap.LiveBytes:N0} bytes)"));
            if (heap.UnscannedThreadStacks > 0)
            {
                writer.WriteLine(string.Create(Invariant, $"- Not counted: objects that only the stacks of {heap.UnscannedThreadStacks:N0} threads referenced, because the dump lacks those stacks"));
            }
        }

        if (report.Types is { } types)
        {
            writer.WriteLine();
            writer.WriteLine(Listed(types, report.Thresholds));
            if (types.Items.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine("| Bytes | Objects | Type |");
                writer.WriteLine("| ---: | ---: | --- |");
                foreach (LiveType type in types.Items)
                {
                    writer.WriteLine(string.Create(Invariant, $"| {HeapFindings.Bytes(type.Bytes)} | {type.Count:N0} | {Escape(type.Type)} |"));
                }
            }
        }

        writer.WriteLine();
        string measured = report.Heap is null ? string.Empty : string.Create(Invariant, $" Measured in {report.Timing.TotalMs:0} ms.");
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.{measured}");
    }

    // "The largest 8 of the 239 types that take at least 1.0 MiB and whose names contain "cache"."
    private static string Listed(LiveTypes types, TypeThresholds thresholds)
    {
        string[] conditions =
        [
            .. thresholds.MinBytes > 0 ? [$"that take at least {HeapFindings.Bytes(thresholds.MinBytes)}"] : Array.Empty<string>(),
            .. thresholds.NameContains is { } contains ? [$"whose names contain \"{Escape(contains)}\""] : Array.Empty<string>(),
        ];
        string which = conditions.Length == 0 ? string.Empty : " " + string.Join(" and ", conditions);
        return (types.Items.Count, types.Total) switch
        {
            (_, 0) => $"No type{which}.",
            (_, 1) => $"1 type{which}.",
            var (shown, total) when shown == total => string.Create(Invariant, $"{total:N0} types{which}."),
            var (shown, total) => string.Create(Invariant, $"The largest {shown:N0} of the {total:N0} types{which}."),
        };
    }
}
