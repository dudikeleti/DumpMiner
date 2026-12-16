// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Rules;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a retained report as Markdown, for people: the roots that keep the most alive, then the owners as a tree.</summary>
public static class MarkdownRetainedWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(RetainedReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# What keeps the heap of {Escape(Path.GetFileName(report.Dump.Path))} alive");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Heap is { } heap)
        {
            writer.WriteLine(string.Create(Invariant, $"- Live heap: {heap.LiveObjects:N0} objects, {HeapFindings.Bytes(heap.LiveBytes)} ({heap.LiveBytes:N0} bytes), {heap.RootCount:N0} roots"));
            writer.WriteLine($"- Kept alive only by several roots together: {HeapFindings.Bytes(heap.SharedBytes)}");
        }

        string threshold = string.Create(Invariant, $"at least {HeapFindings.Bytes(report.Thresholds.MinBytes)}");
        if (report.Roots is { } roots)
        {
            writer.WriteLine();
            writer.WriteLine("## Roots");
            writer.WriteLine();
            writer.WriteLine(Listed(roots.Skip, roots.Items.Count, roots.Total, "root", "roots", threshold));
            if (roots.Items.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine("| Retained | Root |");
                writer.WriteLine("| ---: | --- |");
                foreach (RetainedRoot root in roots.Items)
                {
                    writer.WriteLine($"| {HeapFindings.Bytes(root.RetainedBytes)} | {RootName(root.Kind, root.Name)} |");
                }
            }
        }

        if (report.Owners is { } owners)
        {
            writer.WriteLine();
            writer.WriteLine("## Owners");
            writer.WriteLine();
            writer.WriteLine(Listed(owners.Skip, owners.Items.Count, owners.Total, "owner", "owners", threshold) + " Each owner retains its own objects and those of the owners below it.");
            WriteOwners(owners.Items, writer);
        }

        writer.WriteLine();
        string measured = report.Heap is null ? string.Empty : string.Create(Invariant, $" Measured in {report.Timing.TotalMs:0} ms.");
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.{measured}");
    }

    internal static string Listed(int skip, int shown, int total, string one, string many, string threshold, string verb = "retain") => (skip, shown, total) switch
    {
        (0, _, 1) => $"1 {one} {verb}s {threshold}.",
        (0, _, _) when shown == total => string.Create(Invariant, $"{total:N0} {many} {verb} {threshold}."),
        (0, _, _) => string.Create(Invariant, $"The largest {shown:N0} of the {total:N0} {many} that {verb} {threshold}."),
        (_, 0, _) => string.Create(Invariant, $"No {one} after the largest {skip:N0} of the {total:N0} that {verb} {threshold}."),
        _ => string.Create(Invariant, $"The {many} {skip + 1:N0} to {skip + shown:N0}, largest first, of the {total:N0} that {verb} {threshold}."),
    };

    // A tree: each owner under its parent when the parent is listed; an owner whose parent is not listed starts a
    // tree of its own and shows its whole chain.
    internal static void WriteOwners(IReadOnlyList<RetainedOwner> owners, TextWriter writer)
    {
        if (owners.Count == 0)
        {
            return;
        }

        HashSet<string> listed = [.. owners.Select(o => o.Signature)];
        ILookup<string, RetainedOwner> children = owners.Where(o => o.Parent is not null && listed.Contains(o.Parent)).ToLookup(o => o.Parent!, StringComparer.Ordinal);
        writer.WriteLine();
        foreach (RetainedOwner owner in owners.Where(o => o.Parent is null || !listed.Contains(o.Parent)))
        {
            WriteOwner(owner, children, depth: 0, writer);
        }
    }

    private static void WriteOwner(RetainedOwner owner, ILookup<string, RetainedOwner> children, int depth, TextWriter writer)
    {
        string what = depth == 0
            ? $"{RootName(owner.Root.Kind, owner.Root.Name)} > {string.Join(" > ", owner.Steps.Select(Step))}"
            : Step(owner.Steps[^1]);
        writer.WriteLine(string.Create(Invariant, $"{new string(' ', depth * 2)}- {HeapFindings.Bytes(owner.RetainedBytes)}: {what} ({owner.ObjectCount:N0} {(owner.ObjectCount == 1 ? "object" : "objects")}, {HeapFindings.Bytes(owner.ShallowBytes)} own)"));
        foreach (RetainedOwner child in children[owner.Signature])
        {
            WriteOwner(child, children, depth + 1, writer);
        }
    }

    // A static or thread-static field's name is only Namespace.Type.Field; the other roots' names say what they are.
    internal static string RootName(RootKind kind, string? name) => Escape(RootNames.Text(kind, name));

    internal static string Step(OwnerStep step) => step.Field is { } field ? $"{Escape(field)}: {Escape(step.Type)}" : Escape(step.Type);
}
