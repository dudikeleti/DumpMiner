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
            WriteLiveHeap(heap, writer);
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

    // "The largest 8 of the 239 types that take at least 1.0 MiB and whose names contain "cache"." A later page says where
    // it starts: "Types 21 to 40 of the 239 that take at least 1.0 MiB, largest first."
    private static string Listed(LiveTypes types, TypeThresholds thresholds)
    {
        string[] conditions =
        [
            .. thresholds.MinBytes > 0 ? [$"that take at least {HeapFindings.Bytes(thresholds.MinBytes)}"] : Array.Empty<string>(),
            .. thresholds.NameContains is { } contains ? [$"whose names contain \"{Escape(contains)}\""] : Array.Empty<string>(),
        ];
        string which = conditions.Length == 0 ? string.Empty : " " + string.Join(" and ", conditions);
        return (types.Skip, types.Items.Count, types.Total) switch
        {
            (_, _, 0) => $"No type{which}.",
            (0, _, 1) => $"1 type{which}.",
            (0, var shown, var total) when shown == total => string.Create(Invariant, $"{total:N0} types{which}."),
            (0, var shown, var total) => string.Create(Invariant, $"The largest {shown:N0} of the {total:N0} types{which}."),
            (var skip, 0, var total) => string.Create(Invariant, $"None after the first {skip:N0} of the {total:N0} {(total == 1 ? "type" : "types")}{which}."),
            var (skip, shown, total) => string.Create(Invariant, $"Types {skip + 1:N0} to {skip + shown:N0} of the {total:N0}{which}, largest first."),
        };
    }
}
