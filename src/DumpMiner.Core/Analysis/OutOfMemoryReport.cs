// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The out-of-memory failures the garbage collector recorded, as <c>dumpminer out-of-memory --json</c> writes it and
/// SOS's <c>analyzeoom</c> prints them: for each GC heap, the last allocation it could not satisfy and why.
/// </summary>
public sealed record OutOfMemoryReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the heaps were read and every runtime in the dump was opened; partial when they were read but
    /// another runtime could not be opened; failed when no runtime could be opened, with <see cref="ReasonCode"/>
    /// <c>no-runtime</c>.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heaps were not read; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Number of GC heaps read: 1 for the workstation garbage collector; 0 when not read.</summary>
    public required int Heaps { get; init; }

    /// <summary>
    /// The failures recorded, by heap; empty when no heap recorded one, which SOS prints as "There was no managed OOM
    /// due to allocations on the GC heap", or when the heaps were not read.
    /// </summary>
    public required IReadOnlyList<OutOfMemoryRecord> Records { get; init; }

    /// <summary>Reads the out-of-memory records of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    public static OutOfMemoryReport Read(DumpSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        ClrHeap? heap = session.Runtime?.Heap;
        return new OutOfMemoryReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = RetainedAnalysis.StatusOf(dump, measured: heap is not null),
            ReasonCode = heap is null ? OutcomeReason.NoRuntime : null,
            Heaps = heap?.SubHeaps.Length ?? 0,
            Records = heap is null ? [] : [.. heap.SubHeaps.Where(static h => h.OomInfo is not null).Select(static h => Describe(h.Index, h.OomInfo!))],
        };
    }

    private static OutOfMemoryRecord Describe(int heap, ClrOutOfMemoryInfo info) => new()
    {
        Heap = heap,
        Reason = info.Reason switch
        {
            OutOfMemoryReason.Budget => OomReason.Budget,
            OutOfMemoryReason.CantCommit => OomReason.CantCommit,
            OutOfMemoryReason.CantReserve => OomReason.CantReserve,
            OutOfMemoryReason.LOH => OomReason.LargeObjectSegment,
            OutOfMemoryReason.LowMem => OomReason.LowMemory,
            OutOfMemoryReason.UnproductiveFullGC => OomReason.UnproductiveFullGC,
            OutOfMemoryReason.None => OomReason.None,
            _ => OomReason.Unknown,
        },
        Failure = info.GetMemoryFailure switch
        {
            GetMemoryFailureReason.None => OomFailure.None,
            GetMemoryFailureReason.ReserveSegment => OomFailure.ReserveSegment,
            GetMemoryFailureReason.CommitSegmentBegin => OomFailure.CommitSegmentBegin,
            GetMemoryFailureReason.CommitEphemeralSegment => OomFailure.CommitEphemeralSegment,
            GetMemoryFailureReason.GrowTable => OomFailure.GrowTable,
            GetMemoryFailureReason.CommitTable => OomFailure.CommitTable,
            _ => OomFailure.Unknown,
        },
        // The runtime copies the flag from its record of the failure to get memory, and that record is empty when
        // nothing failed (gc.cpp handle_oom), so the flag reads false whatever the allocation was for.
        LargeObjectHeap = info.GetMemoryFailure == GetMemoryFailureReason.None ? null : info.IsLargeObjectHeap,
        AllocationBytes = checked((long)info.AllocSize),
        FailureBytes = checked((long)info.Size),
        AvailableCommitMegabytes = checked((long)info.AvailablePageFileMB),
        GCIndex = checked((long)info.GCIndex),
    };
}

/// <summary>The last out-of-memory failure one GC heap recorded.</summary>
public sealed record OutOfMemoryRecord
{
    /// <summary>The GC heap's number, from 0; SOS heads its record <c>---------Heap N---------</c> when there are several.</summary>
    public required int Heap { get; init; }

    /// <summary>Why the allocation failed.</summary>
    public required OomReason Reason { get; init; }

    /// <summary>
    /// What the garbage collector failed to get from the operating system; <c>none</c> when it did not ask for more,
    /// and SOS then prints no <c>Details</c> line.
    /// </summary>
    public required OomFailure Failure { get; init; }

    /// <summary>Size in bytes from which an allocation is for the large object heap unless the process changed it.</summary>
    public const long LargeObjectHeapThreshold = 85_000;

    /// <summary>
    /// Whether the allocation was for the large object heap (SOS: <c>LOH</c>) rather than the small object heap
    /// (<c>SOH</c>); null when the runtime did not record it, which it records only with a failure to get memory, so
    /// whenever <see cref="Failure"/> is <c>none</c>. An allocation of 85,000 bytes or more is then for the large object
    /// heap, unless it is a pinned array (the pinned object heap) or the <c>GCLOHThreshold</c> setting raised that size.
    /// </summary>
    public required bool? LargeObjectHeap { get; init; }

    /// <summary>
    /// Size in bytes of the allocation that failed. For the reason <c>budget</c> the runtime records half of generation
    /// 0's smallest budget instead, so the size asked for is not known.
    /// </summary>
    public required long AllocationBytes { get; init; }

    /// <summary>
    /// Size in bytes of the memory the garbage collector failed to get, as SOS prints it in <c>Details</c>; 0 when
    /// <see cref="Failure"/> is <c>none</c>.
    /// </summary>
    public required long FailureBytes { get; init; }

    /// <summary>
    /// Commit space available, in MB, when the garbage collection that failed started, as SOS prints it after <c>on GC
    /// entry available commit space was</c>; 0 when the garbage collector did not record it, and SOS then prints nothing.
    /// </summary>
    public required long AvailableCommitMegabytes { get; init; }

    /// <summary>Number of the garbage collection during which the allocation failed.</summary>
    public required long GCIndex { get; init; }
}

/// <summary>Why an allocation on the GC heap failed. New reasons may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<OomReason>))]
public enum OomReason
{
    /// <summary>A value this version does not know, read from a document of a later version or recorded by a later runtime.</summary>
    Unknown = -1,

    /// <summary>The garbage collector recorded a record without a reason.</summary>
    None,

    /// <summary>The allocation budget was exceeded; SOS: an internal .NET error, likely a bug in the GC.</summary>
    Budget,

    /// <summary>Memory could not be committed; SOS: "Didn't have enough memory to commit".</summary>
    CantCommit,

    /// <summary>Address space could not be reserved; SOS: an internal .NET error, likely a bug in the GC.</summary>
    CantReserve,

    /// <summary>No segment could be allocated for the large object heap; SOS: "Didn't have enough memory to allocate an LOH segment".</summary>
    LargeObjectSegment,

    /// <summary>The process ran low on memory during a garbage collection; SOS: "Low on memory during GC".</summary>
    LowMemory,

    /// <summary>A full garbage collection freed too little; SOS: "Could not do a full GC".</summary>
    UnproductiveFullGC,
}

/// <summary>What the garbage collector failed to get from the operating system. New values may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<OomFailure>))]
public enum OomFailure
{
    /// <summary>A value this version does not know, read from a document of a later version or recorded by a later runtime.</summary>
    Unknown = -1,

    /// <summary>It did not ask the operating system for memory.</summary>
    None,

    /// <summary>Reserving a segment failed; SOS: "Failed to reserve memory".</summary>
    ReserveSegment,

    /// <summary>Committing the start of a segment failed; SOS: "Didn't have enough memory to commit beginning of the segment".</summary>
    CommitSegmentBegin,

    /// <summary>Committing more of the ephemeral segment failed; SOS: "Didn't have enough memory to commit the new ephemeral segment".</summary>
    CommitEphemeralSegment,

    /// <summary>Growing the card table failed; SOS: "Didn't have enough memory to grow the internal GC data structures".</summary>
    GrowTable,

    /// <summary>Committing the card table failed; SOS: "Didn't have enough memory to commit the internal GC data structures".</summary>
    CommitTable,
}
