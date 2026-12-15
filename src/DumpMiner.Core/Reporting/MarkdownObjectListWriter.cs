// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes an object list as Markdown, for people: a table of the largest live objects of one type.</summary>
public static class MarkdownObjectListWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(ObjectListReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        string what = report.Type is { } type ? $"{Escape(type)} objects" : "objects";
        string from = report.MinBytes > 0 ? string.Create(Invariant, $" of {report.MinBytes:N0} bytes or more") : string.Empty;
        writer.WriteLine($"# Live {what}{from} of {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Heap is { } heap)
        {
            WriteLiveHeap(heap, writer);
        }

        if (report.Objects is { } objects)
        {
            writer.WriteLine();
            writer.WriteLine(Listed(objects, report.Type is null ? "No live object is this large." : report.MinBytes > 0 ? "No live object of this type is this large." : "No live object of this type."));
            if (objects.MethodTables.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine($"Method {(objects.MethodTables.Count == 1 ? "table" : "tables")}: {string.Join(", ", objects.MethodTables)}.");
            }
            if (objects.Items.Count > 0 && report.Type is null)
            {
                writer.WriteLine();
                writer.WriteLine("| Address | Type | Size |");
                writer.WriteLine("| --- | --- | --- |");
                foreach (HeapObject heapObject in objects.Items)
                {
                    writer.WriteLine($"| {heapObject.Address} | {Escape(heapObject.Type)} | {SizeAndPlace(heapObject)} |");
                }
            }
            else if (objects.Items.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine("| Address | Size |");
                writer.WriteLine("| --- | --- |");
                foreach (HeapObject heapObject in objects.Items)
                {
                    writer.WriteLine($"| {heapObject.Address} | {SizeAndPlace(heapObject)} |");
                }
            }
        }

        writer.WriteLine();
        string measured = report.Heap is null ? string.Empty : string.Create(Invariant, $" Measured in {report.Timing.TotalMs:0} ms.");
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.{measured}");
    }

    // "The largest 50 of the 4,096 objects, 192.0 KiB (196,608 bytes) in all."
    private static string Listed(LiveObjectList objects, string none)
    {
        string all = $"{Size(objects.Bytes)} in all";
        return (objects.Skip, objects.Items.Count, objects.Total) switch
        {
            (_, _, 0) => none,
            (0, 1, 1) => $"1 object, {all}.",
            (0, var shown, var total) when shown == total => string.Create(Invariant, $"{total:N0} objects, {all}."),
            (0, var shown, var total) => string.Create(Invariant, $"The largest {shown:N0} of the {total:N0} objects, {all}."),
            (var skip, 0, var total) => string.Create(Invariant, $"{total:N0} objects, {all}; none after the first {skip:N0}."),
            var (skip, shown, total) => string.Create(Invariant, $"Objects {skip + 1:N0} to {skip + shown:N0} of {total:N0}, largest first, {all}."),
        };
    }
}
