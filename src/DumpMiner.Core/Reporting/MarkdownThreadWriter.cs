// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>
/// Writes a thread report as Markdown, for people: every thread in a table, as SOS's <c>clrthreads</c> lists them, then
/// each group of threads with identical stacks, largest first.
/// </summary>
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
        WriteTable(report.ThreadList, writer);
        foreach (ThreadGroupEvidence group in report.Groups)
        {
            writer.WriteLine();
            writer.WriteLine($"## {Escape(group.Title)}");
            writer.WriteLine();
            writer.WriteLine($"Threads: {string.Join(", ", group.Threads.Select(MarkdownReportWriter.Thread))}. Stack signature `{group.StackSignature}`.");
            MarkdownReportWriter.WriteStack(group.Frames, group.FrameCount, group.FrameCountIsLowerBound, header: null, writer);
        }
    }

    /// <summary>
    /// The thread table, with the columns of <c>clrthreads</c>: DBG is the thread's number in the dump, ID its managed
    /// ID, and an operating system thread the runtime has no record of fills only the first columns.
    /// </summary>
    private static void WriteTable(IReadOnlyList<ThreadDetails> threads, TextWriter writer)
    {
        if (threads.Count == 0)
        {
            return;
        }

        int runtime = threads.Count(t => t.ManagedThreadId is not null);
        int os = threads.Count(t => t.DebuggerIndex is not null);
        int unstarted = threads.Count(t => t.IsUnstarted);
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"- Threads the runtime knows: {runtime}, {threads.Count(t => t is { ManagedThreadId: not null, IsAlive: false, IsUnstarted: false })} of them ended{(unstarted == 0 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $", {unstarted} not started"))}; operating system threads in the dump: {os}, {threads.Count(t => t.ManagedThreadId is null)} of them unknown to the runtime"));
        writer.WriteLine();
        writer.WriteLine("## Thread table");
        writer.WriteLine();
        writer.WriteLine("| DBG | ID | OSID | ThreadOBJ | State | GC mode | GC alloc context | Domain | Lock count | Apt | Name | Roles | Exception |");
        writer.WriteLine("| ---: | ---: | --- | --- | --- | --- | --- | --- | ---: | --- | --- | --- | --- |");
        foreach (ThreadDetails thread in threads)
        {
            string allocation = thread.AllocationContext is { } context ? $"{context.Start}:{context.End}" : thread.ManagedThreadId is null ? string.Empty : "none";
            string roles = string.Join(", ", [.. thread.ManagedThreadId is null ? ["no .NET thread"] : thread.IsAlive ? Array.Empty<string>() : [thread.IsUnstarted ? "not started" : "ended"], .. thread.Roles.Select(r => Words(r))]);
            string exception = thread.CurrentException is { } current ? $"{Escape(current.Type)} {current.Address}" : string.Empty;
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"| {thread.DebuggerIndex} | {thread.ManagedThreadId} | 0x{thread.OSThreadId:x} | {thread.Address} | {thread.State} | {(thread.GcMode is { } mode ? Words(mode) : null)} | {allocation} | {thread.Domain} | {thread.LockCount} | {Apartment(thread.Apartment)} | {(thread.Name is { } name ? Escape(name) : null)} | {roles} | {exception} |"));
        }
    }

    private static string Apartment(ThreadApartment? apartment) => apartment switch
    {
        ThreadApartment.Sta => "STA",
        ThreadApartment.Mta => "MTA",
        ThreadApartment.None => "none",
        _ => string.Empty,
    };
}
