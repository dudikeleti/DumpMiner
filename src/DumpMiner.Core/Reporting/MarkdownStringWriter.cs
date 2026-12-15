// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Rules;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a string report as Markdown, for people: the string values kept most often, by the bytes their copies take.</summary>
public static class MarkdownStringWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(StringReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        string which = report.Thresholds.Liveness switch { Liveness.Dead => "Dead strings", Liveness.All => "Strings", _ => "Live strings" };
        writer.WriteLine($"# {which} of {Escape(Path.GetFileName(report.Dump.Path))} by value");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Heap is { } heap)
        {
            WriteLiveHeap(heap, writer);
        }

        if (report.Strings is { } strings)
        {
            writer.WriteLine(string.Create(Invariant, $"- Strings counted: {strings.Objects:N0}, {HeapFindings.Bytes(strings.Bytes)}, of {strings.Values:N0} values"));
            writer.WriteLine(string.Create(Invariant, $"- Bytes of copies beyond the first of each value: {HeapFindings.Bytes(strings.WastedBytes)}"));
        }

        if (report.Values is { } values)
        {
            writer.WriteLine();
            string kept = string.Create(Invariant, $"kept at least {report.Thresholds.MinCount:N0} {(report.Thresholds.MinCount == 1 ? "time" : "times")}");
            writer.WriteLine((values.Items.Count, values.Total) switch
            {
                (_, 0) => $"No value is {kept}.",
                var (shown, total) when shown == total => string.Create(Invariant, $"{total:N0} {(total == 1 ? "value is" : "values are")} {kept}."),
                var (shown, total) => string.Create(Invariant, $"{shown:N0} of the {total:N0} values {kept}, from value {values.Skip + 1:N0}."),
            });
            if (values.Items.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine("| Copies | Bytes | Wasted bytes | Length | Value | Hash | First at |");
                writer.WriteLine("| ---: | ---: | ---: | ---: | --- | --- | --- |");
                foreach (StringValue value in values.Items)
                {
                    string text = value.Value is null ? "not read" : $"\"{Escape(value.Value)}\"{(value.Value.Length < value.Length ? " (cut)" : string.Empty)}";
                    writer.WriteLine(string.Create(Invariant, $"| {value.Count:N0} | {value.Bytes:N0} | {value.WastedBytes:N0} | {value.Length:N0} | {text} | {value.Hash} | {value.Example} |"));
                }
            }
        }

        writer.WriteLine();
        string measured = report.Heap is null ? string.Empty : string.Create(Invariant, $" Measured in {report.Timing.TotalMs:0} ms.");
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.{measured}");
    }
}
