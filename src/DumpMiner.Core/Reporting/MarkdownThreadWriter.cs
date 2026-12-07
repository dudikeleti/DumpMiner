// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a thread report as Markdown, for people: each group of threads with identical stacks, largest first.</summary>
public static class MarkdownThreadWriter
{
    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(ThreadReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# Threads of {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"- Live managed threads: {report.Threads}, in {report.Groups.Count} {(report.Groups.Count == 1 ? "group" : "groups")} with identical stacks"));
        foreach (ThreadGroupEvidence group in report.Groups)
        {
            writer.WriteLine();
            writer.WriteLine($"## {Escape(group.Title)}");
            writer.WriteLine();
            writer.WriteLine($"Threads: {string.Join(", ", group.Threads.Select(MarkdownReportWriter.Thread))}. Stack signature `{group.StackSignature}`.");
            MarkdownReportWriter.WriteStack(group.Frames, group.FrameCount, group.FrameCountIsLowerBound, header: null, writer);
        }
    }
}
