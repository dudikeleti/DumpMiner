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

        ListPage page = report.Page;
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"- Threads waiting for a lock: {report.Waiting}, for {page.Total} {(page.Total == 1 ? "lock" : "locks")}"));
        if (page.Skip > 0 || page.Truncated)
        {
            writer.WriteLine();
            writer.WriteLine(HeapListHeader.Listed(page.Skip, report.Locks.Count, page.Total, "locks", "No lock."));
        }

        if (report.Locks.Count > 0)
        {
            MarkdownReportWriter.WriteLocks(report.Locks, writer);
        }

        if (report.Locks.Any(static l => l.State is not null))
        {
            writer.WriteLine();
            writer.WriteLine("| Lock | Kept in | Sync block index | SyncBlock | MonitorHeld | Recursion | Waiting | Owner's Thread object | System.Threading.Lock |");
            writer.WriteLine("|---|---|---:|---|---:|---:|---:|---|---|");
            foreach (LockEntry entry in report.Locks)
            {
                if (entry.State is { } s)
                {
                    writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {entry.LockObject.Address} | {Words(s.Storage)} | {s.SyncBlockIndex?.ToString(CultureInfo.InvariantCulture) ?? "none"} | {s.SyncBlock ?? "not read"} | {s.MonitorHeld?.ToString(CultureInfo.InvariantCulture) ?? "not read"} | {s.Recursion} | {s.Waiting?.ToString(CultureInfo.InvariantCulture) ?? "not known"} | {s.OwnerThreadObject ?? "none"} | {s.Lock ?? "none"} |"));
                }
            }
        }

        if (report.UnknownWaiters.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"Waiting for a lock their stacks do not identify: {string.Join(", ", report.UnknownWaiters.Select(MarkdownReportWriter.Thread))}.");
        }
    }
}
