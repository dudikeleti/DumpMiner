// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes an out-of-memory report as Markdown, for people, with SOS's <c>analyzeoom</c> wording.</summary>
public static class MarkdownOutOfMemoryWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(OutOfMemoryReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# Out-of-memory failures of {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Status == AnalysisStatus.Failed)
        {
            return;
        }

        writer.WriteLine(string.Create(Invariant, $"- GC heaps read: {report.Heaps:N0}"));
        writer.WriteLine();
        if (report.Records.Count == 0)
        {
            writer.WriteLine("No heap recorded an allocation that failed for lack of memory: there was no managed OOM due to allocations on the GC heap.");
            return;
        }

        foreach (OutOfMemoryRecord record in report.Records)
        {
            writer.WriteLine(string.Create(Invariant, $"## Heap {record.Heap}"));
            writer.WriteLine();
            string size = record.Reason == OomReason.Budget
                ? "size not recorded (the runtime records an internal budget instead)"
                : string.Create(Invariant, $"{record.AllocationBytes:N0} bytes");
            writer.WriteLine(string.Create(Invariant, $"- Allocation that failed: {size}, {Heap(record)}, during garbage collection {record.GCIndex:N0}"));
            writer.WriteLine($"- Reason ({Words(record.Reason)}): {ReasonText(record.Reason)}");
            if (record.Failure != OomFailure.None)
            {
                writer.WriteLine(string.Create(Invariant, $"- Details ({Words(record.Failure)}): {(record.LargeObjectHeap == true ? "LOH" : "SOH")} {FailureText(record.Failure)} {record.FailureBytes:N0} bytes"));
            }

            if (record.AvailableCommitMegabytes != 0)
            {
                writer.WriteLine(string.Create(Invariant, $"- On GC entry available commit space was {record.AvailableCommitMegabytes:N0} MB"));
            }

            writer.WriteLine();
        }
    }

    /// <summary>The heap the allocation was for, as the runtime recorded it, or as its size tells when it did not.</summary>
    private static string Heap(OutOfMemoryRecord record) => record.LargeObjectHeap switch
    {
        true => "on the large object heap",
        false => "on the small object heap",
        null when record.Reason != OomReason.Budget && record.AllocationBytes >= OutOfMemoryRecord.LargeObjectHeapThreshold =>
            "on a heap the runtime did not record (by its size, the large object heap, unless the array was pinned or GCLOHThreshold raised that size)",
        null => "on a heap the runtime did not record",
    };

    /// <summary>SOS's text for <paramref name="reason"/>.</summary>
    internal static string ReasonText(OomReason reason) => reason switch
    {
        OomReason.Budget or OomReason.CantReserve => "OOM was due to an internal .Net error, likely a bug in the GC",
        OomReason.CantCommit => "Didn't have enough memory to commit",
        OomReason.LargeObjectSegment => "Didn't have enough memory to allocate an LOH segment",
        OomReason.LowMemory => "Low on memory during GC",
        OomReason.UnproductiveFullGC => "Could not do a full GC",
        OomReason.None => "none recorded",
        _ => "a reason this version does not know",
    };

    /// <summary>SOS's text for <paramref name="failure"/>.</summary>
    internal static string FailureText(OomFailure failure) => failure switch
    {
        OomFailure.ReserveSegment => "Failed to reserve memory",
        OomFailure.CommitSegmentBegin => "Didn't have enough memory to commit beginning of the segment",
        OomFailure.CommitEphemeralSegment => "Didn't have enough memory to commit the new ephemeral segment",
        OomFailure.GrowTable => "Didn't have enough memory to grow the internal GC data structures",
        OomFailure.CommitTable => "Didn't have enough memory to commit the internal GC data structures",
        OomFailure.None => "none",
        _ => "a failure this version does not know",
    };
}
