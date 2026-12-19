// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a sync block report as Markdown, for people: the runtime's sync block table, as SOS's <c>syncblk -all</c> prints it.</summary>
public static class MarkdownSyncBlockWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(SyncBlockReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# Sync blocks of {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Entries is not { } entries)
        {
            return;
        }

        writer.WriteLine($"- Read through: {Words(report.Source ?? SyncBlockSource.Unknown)}");
        writer.WriteLine(string.Create(Invariant, $"- Entries: {report.Total:N0}, of which {report.Free:N0} free; monitors held: {report.Held:N0}"));
        writer.WriteLine();
        string which = report.HeldOnly ? "entries whose monitor a thread holds" : "entries";
        writer.WriteLine((entries.Items.Count, entries.Total) switch
        {
            (_, 0) => $"No {which}.",
            var (shown, total) when shown == total => string.Create(Invariant, $"{total:N0} {which}."),
            var (shown, total) => string.Create(Invariant, $"{shown:N0} of the {total:N0} {which}, from entry {entries.Skip + 1:N0}."),
        });
        if (entries.Items.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("| Index | SyncBlock | MonitorHeld | Recursion | Waiting | In Monitor.Wait | Owning thread | Object | Hash code | Lock | Interop |");
        writer.WriteLine("| ---: | --- | ---: | ---: | ---: | --- | --- | --- | ---: | --- | --- |");
        foreach (SyncBlockEntry entry in entries.Items)
        {
            string owner = entry.Owner is { } o
                ? o.Thread is { } t ? string.Create(Invariant, $"{o.ThreadObject}, managed thread {t.ManagedThreadId}, OS thread 0x{t.OSThreadId:x}") : $"{o.ThreadObject}, no live thread"
                : "none";
            string target = entry.Free ? "free" : entry.Target is { } obj ? $"{obj.Address} {Escape(obj.Type)}" : "not known";
            string interop = entry.Interop is not { } i ? "not known"
                : string.Join(", ", (string[])[.. i.ComCallableWrapper ? ["COM callable wrapper"] : Array.Empty<string>(), .. i.RuntimeCallableWrapper ? ["runtime callable wrapper"] : Array.Empty<string>(), .. i.ClassFactory ? ["class factory"] : Array.Empty<string>()]) is { Length: > 0 } flags ? flags : "none";
            string pulsable = entry.PulsableThreads is { Count: > 0 } named
                ? string.Join(", ", named.Select(w => w.Thread is { } t ? string.Create(Invariant, $"thread {t.ManagedThreadId}") : $"{w.ThreadObject}, no live thread"))
                : entry.Pulsable is { } count ? count.ToString(Invariant) : "not known";
            string hash = entry.HashCode is { } code ? code.ToString(Invariant) : entry.HashCodeKnown is true ? "none" : "not known";
            writer.WriteLine(string.Create(Invariant, $"| {entry.Index} | {entry.SyncBlock ?? "not read"} | {(entry.MonitorHeld is { } held ? held.ToString(Invariant) : "not read")} | {entry.Recursion} | {(entry.Waiting is { } waiting ? waiting.ToString(Invariant) : "not known")} | {pulsable} | {owner} | {target} | {hash} | {entry.Lock ?? "none"} | {interop} |"));
        }
    }
}
