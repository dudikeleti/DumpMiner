// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes an object list as Markdown, for people: a table of the largest objects of one type.</summary>
public static class MarkdownObjectListWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(ObjectListReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        string what = report.Type is { } type ? $"{Escape(type)} objects" : report.MethodTable is { } methodTable ? $"objects of method table {methodTable}" : "objects";
        string from = report.MaxBytes switch
        {
            { } max when report.MinBytes > 0 => string.Create(Invariant, $" of {report.MinBytes:N0} to {max:N0} bytes"),
            null when report.MinBytes > 0 => string.Create(Invariant, $" of {report.MinBytes:N0} bytes or more"),
            { } max => string.Create(Invariant, $" of {max:N0} bytes or less"),
            null => string.Empty,
        };
        string liveness = report.Liveness switch { Liveness.Dead => "Dead", Liveness.All => "Live and dead", _ => "Live" };
        string part = report.Generation is { } generation ? $" {MarkdownTypeWriter.Part(generation)}" : string.Empty;
        writer.WriteLine($"# {liveness} {what}{from}{part} of {Escape(Path.GetFileName(report.Dump.Path))}");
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
            string noun = report.Liveness switch { Liveness.Dead => "dead object", Liveness.All => "object", _ => "live object" };
            bool sized = report.MinBytes > 0 || report.MaxBytes is not null;
            writer.WriteLine(Listed(objects, report.Type is null && report.MethodTable is null ? $"No {noun} is this large." : sized ? $"No {noun} of this type is this large." : $"No {noun} of this type."));
            bool types = report.Type is null && report.MethodTable is null;
            if (report.MethodTable is null && objects.MethodTables.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine($"Method {(objects.MethodTables.Count == 1 ? "table" : "tables")}: {string.Join(", ", objects.MethodTables)}.");
            }

            if (report.MethodTable is not null && objects.Items is [var first, ..])
            {
                writer.WriteLine();
                writer.WriteLine($"- Type: {Escape(first.Type)}");
            }

            bool live = report.Liveness == Liveness.All;
            if (objects.Items.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine($"| Address |{(types ? " Type |" : string.Empty)} Size |{(live ? " Live |" : string.Empty)}");
                writer.WriteLine($"| --- |{(types ? " --- |" : string.Empty)} --- |{(live ? " --- |" : string.Empty)}");
                foreach (HeapObject heapObject in objects.Items)
                {
                    string reached = live ? (heapObject.Live == true ? " yes |" : " no |") : string.Empty;
                    writer.WriteLine($"| {heapObject.Address} |{(types ? $" {Escape(heapObject.Type)} |" : string.Empty)} {SizeAndPlace(heapObject)} |{reached}");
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
