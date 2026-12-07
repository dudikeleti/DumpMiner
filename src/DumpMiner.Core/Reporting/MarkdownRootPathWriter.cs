// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a root path report as Markdown, for people: the object, then each root with its chain of references.</summary>
public static class MarkdownRootPathWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(RootPathReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine(report.Target is { } target
            ? $"# Roots of {Escape(target.Type)} at {target.Address}"
            : $"# Roots of an object in {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Target is { } heapObject)
        {
            writer.WriteLine($"- Size: {SizeAndPlace(heapObject)}");
        }

        if (report.Roots is { } roots)
        {
            string shown = roots.Truncated ? string.Create(Invariant, $"; the {roots.Items.Count:N0} nearest are shown") : string.Empty;
            writer.WriteLine(report.Live == true
                ? string.Create(Invariant, $"- Live: yes, {roots.Total:N0} {(roots.Total == 1 ? "root reaches" : "roots reach")} it{shown}.")
                : report.Target?.Generation == ObjectGeneration.Frozen
                    ? "- Live: no root reaches it, but it is in a frozen segment, which the garbage collector never frees."
                    : "- Live: no. No root reaches it: it is garbage, which a collection of its generation frees, after running its finalizer if it has one.");
        }

        if (report.UnscannedThreadStacks is > 0 and var unscanned)
        {
            writer.WriteLine(string.Create(Invariant, $"- Unscanned threads: {unscanned:N0}. Their stacks could not be read, so an object only their locals hold reads as not live."));
        }

        int number = 0;
        foreach (RootPath path in report.Roots?.Items ?? [])
        {
            writer.WriteLine();
            writer.WriteLine(string.Create(Invariant, $"## {++number}. {MarkdownRetainedWriter.RootName(path.Root.Kind, path.Root.Name)}, {path.Length:N0} {(path.Length == 1 ? "step" : "steps")}"));
            writer.WriteLine();
            for (int i = 0; i < path.Steps.Count; i++)
            {
                if (i == path.OmittedAfter)
                {
                    int left = path.Length - path.Steps.Count;
                    writer.WriteLine(string.Create(Invariant, $"- ({left:N0} {(left == 1 ? "step" : "steps")} left out)"));
                }

                PathStep step = path.Steps[i];
                int position = path.OmittedAfter is { } omitted && i >= omitted ? path.Length - (path.Steps.Count - i) + 1 : i + 1;
                string field = step.Field is { } name ? $", referenced by field {Escape(name)}" : string.Empty;
                writer.WriteLine(string.Create(Invariant, $"{position}. {Escape(step.Type)} at {step.Address}{field}"));
            }

            writer.WriteLine();
            writer.WriteLine($"Signature `{path.Signature}`.");
        }

        writer.WriteLine();
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.");
    }
}
