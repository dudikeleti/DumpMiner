// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a referrer report as Markdown, for people: the object, the roots that hold it, then its referrers.</summary>
public static class MarkdownReferrerWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(ReferrerReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine(report.Target is { } target
            ? $"# Referrers of {Escape(target.Type)} at {target.Address}"
            : $"# Referrers of an object in {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Target is { } heapObject)
        {
            writer.WriteLine($"- Size: {SizeAndPlace(heapObject)}");
        }

        if (report.Live == false)
        {
            writer.WriteLine(report.Target?.Generation == ObjectGeneration.Frozen
                ? "- Live: no root reaches it, but it is in a frozen segment, which the garbage collector never frees. Only references between live objects are indexed, so its referrers are not listed."
                : "- Live: no. No root reaches it: it is garbage. Only references between live objects are indexed, so its referrers are not listed.");
        }

        if (report is { Live: null, ReasonCode: OutcomeReason.DumpDamaged })
        {
            writer.WriteLine("- Live: not known. No root reaches it in what is left of the dump, and what kept it alive can be in the lost part. Only references between live objects are indexed, so its referrers are not listed.");
        }

        if (report.UnscannedThreadStacks is > 0 and var unscanned)
        {
            writer.WriteLine(string.Create(Invariant, $"- Unscanned threads: {unscanned:N0}. Their stacks could not be read, so an object only their locals hold reads as not live."));
        }

        if (report.Roots is { } roots)
        {
            writer.WriteLine();
            writer.WriteLine("## Roots that reference it");
            writer.WriteLine();
            if (roots.Count == 0)
            {
                writer.WriteLine("None: only other objects reference it.");
            }

            foreach (PathRoot root in roots)
            {
                writer.WriteLine($"- {MarkdownRetainedWriter.RootName(root.Kind, root.Name)}");
            }
        }

        if (report.Referrers is { } referrers)
        {
            writer.WriteLine();
            writer.WriteLine("## Objects that reference it");
            writer.WriteLine();
            writer.WriteLine(referrers.Total == 0
                ? "None: only roots reference it."
                : string.Create(Invariant, $"{referrers.Total:N0} {(referrers.Total == 1 ? "object" : "objects")} of {referrers.ByType.Count:N0} {(referrers.ByType.Count == 1 ? "type" : "types")}."));
            if (referrers.ByType.Count > 1)
            {
                writer.WriteLine();
                writer.WriteLine("| Objects | Type |");
                writer.WriteLine("|---:|---|");
                foreach (ReferrerTypeCount type in referrers.ByType)
                {
                    writer.WriteLine(string.Create(Invariant, $"| {type.Count:N0} | {Escape(type.Type)} |"));
                }
            }

            if (referrers.Items.Count > 0)
            {
                writer.WriteLine();
                string of = referrers.Type is { } only ? $" of type {Escape(only)}" : string.Empty;
                writer.WriteLine(referrers.Items.Count == referrers.Matching
                    ? $"Each referrer{of}, and how it references the object:"
                    : string.Create(Invariant, $"Referrers{of} {referrers.Skip + 1:N0} to {referrers.Skip + referrers.Items.Count:N0} of {referrers.Matching:N0}, and how each references the object:"));
                writer.WriteLine();
                foreach (Referrer referrer in referrers.Items)
                {
                    writer.WriteLine($"- {Escape(referrer.Type)} at {referrer.Address}, {How(referrer)}");
                }
            }
            else if (referrers.Matching > 0)
            {
                writer.WriteLine();
                writer.WriteLine(string.Create(Invariant, $"No referrer is listed past the first {referrers.Matching:N0}."));
            }
            else if (referrers.Type is { } missing)
            {
                writer.WriteLine();
                writer.WriteLine($"No referrer is of type {Escape(missing)}.");
            }
        }

        writer.WriteLine();
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.");
    }

    private static string How(Referrer referrer)
    {
        string how = referrer switch
        {
            { Kind: ReferenceKind.DependentHandle } => "through a dependent handle whose key it is, as a ConditionalWeakTable entry",
            { Kind: ReferenceKind.Element, Index: { } index, Field: { } field } => string.Create(Invariant, $"in field {Escape(field)} of element {index:N0}"),
            { Kind: ReferenceKind.Element, Index: { } index } => string.Create(Invariant, $"in element {index:N0}"),
            { Field: { } name } => $"in field {Escape(name)}",
            _ => "in a slot that no field of its type declares",
        };
        return referrer.Slots == 1 ? $"{how}." : string.Create(Invariant, $"{how}, and {referrer.Slots - 1:N0} more {(referrer.Slots == 2 ? "slot" : "slots")}.");
    }
}
