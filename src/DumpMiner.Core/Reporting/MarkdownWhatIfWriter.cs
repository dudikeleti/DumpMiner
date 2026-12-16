// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Rules;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a what-if report as Markdown, for people: the cuts, what they would free, then who keeps the rest.</summary>
public static class MarkdownWhatIfWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(WhatIfReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# What {Escape(Path.GetFileName(report.Dump.Path))} would free without these references");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        writer.WriteLine();
        writer.WriteLine("| Cut | References matched |");
        writer.WriteLine("| --- | ---: |");
        foreach (WhatIfCut cut in report.Cuts)
        {
            writer.WriteLine(string.Create(Invariant, $"| {Escape(cut.Cut)} | {(cut.MatchedReferences is { } matched ? matched.ToString("N0", Invariant) : "not measured")} |"));
        }

        if (report is { Before: { } before, After: { } after, Freed: { } freed })
        {
            writer.WriteLine();
            writer.WriteLine("## Freed");
            writer.WriteLine();
            writer.WriteLine(string.Create(Invariant, $"{freed.Objects:N0} objects, {HeapFindings.Bytes(freed.Bytes)} ({freed.Bytes:N0} bytes): the live heap goes from {HeapFindings.Bytes(before.LiveBytes)} to {HeapFindings.Bytes(after.LiveBytes)}."));
            string threshold = string.Create(Invariant, $"at least {HeapFindings.Bytes(report.Thresholds.MinBytes)}");
            if (freed.Types.Total > 0)
            {
                writer.WriteLine();
                writer.WriteLine(MarkdownRetainedWriter.Listed(freed.Types.Skip, freed.Types.Items.Count, freed.Types.Total, "type", "types", threshold, verb: "free"));
                writer.WriteLine();
                writer.WriteLine("| Freed | Objects | Type |");
                writer.WriteLine("| ---: | ---: | --- |");
                foreach (FreedType type in freed.Types.Items)
                {
                    writer.WriteLine(string.Create(Invariant, $"| {HeapFindings.Bytes(type.Bytes)} | {type.Objects:N0} | {Escape(type.Type)} |"));
                }
            }
        }

        if (report.Owners is { } owners)
        {
            writer.WriteLine();
            writer.WriteLine("## Owners without these references");
            writer.WriteLine();
            writer.WriteLine(MarkdownRetainedWriter.Listed(owners.Skip, owners.Items.Count, owners.Total, "owner", "owners", string.Create(Invariant, $"at least {HeapFindings.Bytes(report.Thresholds.MinBytes)}")));
            MarkdownRetainedWriter.WriteOwners(owners.Items, writer);
        }

        writer.WriteLine();
        string measured = report.Before is null ? string.Empty : string.Create(Invariant, $" Measured in {report.Timing.TotalMs:0} ms.");
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.{measured}");
    }
}
