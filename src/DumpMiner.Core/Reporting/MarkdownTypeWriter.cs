// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Rules;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a type report as Markdown, for people: a table of the types whose objects take the most bytes.</summary>
public static class MarkdownTypeWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(TypeReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        TypeThresholds thresholds = report.Thresholds;
        writer.WriteLine($"# {Objects(thresholds.Liveness, thresholds.Generation)} of {Escape(Path.GetFileName(report.Dump.Path))} by {(thresholds.ByMethodTable ? "method table" : "type")}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Heap is { } heap)
        {
            WriteLiveHeap(heap, writer);
        }

        if (report.AllObjects is { } all)
        {
            WriteHeapTally(all, thresholds.Generation, writer);
        }

        if (report.Types is { } types)
        {
            writer.WriteLine();
            writer.WriteLine(Listed(types, report.Thresholds));
            bool split = thresholds.Liveness == Liveness.All;
            if (types.Items.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine($"| Bytes | Objects |{(split ? " Live | Dead |" : string.Empty)} Type |{(thresholds.ByMethodTable ? " Method table | Module |" : string.Empty)}");
                writer.WriteLine($"| ---: | ---: |{(split ? " ---: | ---: |" : string.Empty)} --- |{(thresholds.ByMethodTable ? " --- | --- |" : string.Empty)}");
                foreach (LiveType type in types.Items)
                {
                    string liveDead = split ? string.Create(Invariant, $" {type.Live?.Count:N0} | {type.Dead?.Count:N0} |") : string.Empty;
                    string methodTable = thresholds.ByMethodTable ? $" {type.MethodTable} | {Escape(type.Module ?? "not known")} |" : string.Empty;
                    writer.WriteLine(string.Create(Invariant, $"| {HeapFindings.Bytes(type.Bytes)} | {type.Count:N0} |{liveDead} {Escape(type.Type)} |{methodTable}"));
                }
            }
        }

        writer.WriteLine();
        string measured = report.Heap is null ? string.Empty : string.Create(Invariant, $" Measured in {report.Timing.TotalMs:0} ms.");
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.{measured}");
    }

    // "Live objects", "Dead objects in generation 2", "All objects in the large object heap".
    private static string Objects(Liveness liveness, ObjectGeneration? generation) =>
        (liveness switch { Liveness.Dead => "Dead objects", Liveness.All => "All objects", _ => "Live objects" }) + (generation is { } part ? $" {Part(part)}" : string.Empty);

    /// <summary>The objects of a part of the heap or the whole heap by liveness, and its free space.</summary>
    internal static void WriteHeapTally(HeapTally tally, ObjectGeneration? generation, TextWriter writer)
    {
        string where = generation is { } part ? Part(part) : "on the heap";
        writer.WriteLine(string.Create(Invariant, $"- Objects {where}: {tally.Live.Count + tally.Dead.Count:N0}, {HeapFindings.Bytes(tally.Live.Bytes + tally.Dead.Bytes)}, in {tally.Segments:N0} segments or regions"));
        writer.WriteLine(string.Create(Invariant, $"  - Live: {tally.Live.Count:N0} objects, {HeapFindings.Bytes(tally.Live.Bytes)}"));
        writer.WriteLine(string.Create(Invariant, $"  - Dead, which no root reaches: {tally.Dead.Count:N0} objects, {HeapFindings.Bytes(tally.Dead.Bytes)}"));
        writer.WriteLine(string.Create(Invariant, $"  - Free space between objects: {tally.Free.Count:N0} gaps, {HeapFindings.Bytes(tally.Free.Bytes)}"));
    }

    // "in generation 0", "in the large object heap".
    internal static string Part(ObjectGeneration generation) => generation switch
    {
        ObjectGeneration.Gen0 => "in generation 0",
        ObjectGeneration.Gen1 => "in generation 1",
        ObjectGeneration.Gen2 => "in generation 2",
        ObjectGeneration.Large => "in the large object heap",
        ObjectGeneration.Pinned => "in the pinned object heap",
        ObjectGeneration.Frozen => "in frozen segments",
        _ => "in a part of the heap this version does not know",
    };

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
