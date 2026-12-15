// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a lock report as Markdown, for people: each lock that threads wait for, its owner and its waiters.</summary>
public static class MarkdownLockWriter
{
    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(LockReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# Locks of {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Status == AnalysisStatus.Failed)
        {
            return;
        }

        LockEntryList locks = report.Locks;
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"- Threads waiting for a lock: {report.Waiting}, for {locks.Total} {(locks.Total == 1 ? "lock" : "locks")}"));
        if (locks.Skip > 0 || locks.Truncated)
        {
            writer.WriteLine();
            writer.WriteLine(HeapListHeader.Listed(locks.Skip, locks.Items.Count, locks.Total, "locks", "No lock."));
        }

        if (locks.Items.Count > 0)
        {
            MarkdownReportWriter.WriteLocks(locks.Items, writer);
        }

        if (report.UnknownWaiters.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"Waiting for a lock their stacks do not identify: {string.Join(", ", report.UnknownWaiters.Select(MarkdownReportWriter.Thread))}.");
        }
    }
}
