// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes the code that sets and uses a member as Markdown, for people.</summary>
public static class MarkdownMemberUsageWriter
{
    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(MemberUsageReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# {Escape(report.Target)} in the code of {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        foreach (MemberUsage usage in report.Members ?? [])
        {
            writer.WriteLine();
            writer.WriteLine($"## {Escape(usage.Member)}{(usage.Parameters is { } parameters ? $"({string.Join(", ", parameters.Select(Escape))})" : string.Empty)}");
            writer.WriteLine();
            (string what, string reads, string read) = usage.Kind switch
            {
                MemberKind.Method => ("A method that returns", "calls", "call"),
                MemberKind.Static => ("A static field of type", "reads", "read"),
                _ => ("A field of type", "reads", "read"),
            };
            writer.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{what} {Escape(usage.Type)}, defined in {Escape(usage.Module)}. {usage.CountReaders:N0} {(usage.CountReaders == 1 ? $"method {reads}" : $"methods {read}")} it."));
            MemberUsageText.Write(usage, writer);
        }

        writer.WriteLine();
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.");
    }
}
