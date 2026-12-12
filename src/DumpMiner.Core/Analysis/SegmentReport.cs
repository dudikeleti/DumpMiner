// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The memory the garbage collector manages in a dump, as <c>dumpminer segments --json</c> writes it: each segment or
/// region of the managed heap, where its objects are and how much memory it has committed and reserved.
/// </summary>
public sealed record SegmentReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the segments were read and every runtime in the dump was opened; partial when the segments were read
    /// but another runtime could not be opened; failed when no runtime could be opened, with <see cref="ReasonCode"/>
    /// <c>no-runtime</c>.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the segments were not read; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Whether the process ran the server garbage collector, with a heap per processor; null when not read.</summary>
    public required bool? Server { get; init; }

    /// <summary>
    /// Whether the heap is made of regions (.NET 7 and later), small blocks that move between generations, rather than of
    /// a few large segments; null when not read.
    /// </summary>
    public required bool? Regions { get; init; }

    /// <summary>Number of heaps: 1 for the workstation garbage collector; 0 when not read.</summary>
    public required int Heaps { get; init; }

    /// <summary>The segments added up by kind, in the order of <see cref="SegmentKind"/>; empty when they were not read.</summary>
    public required IReadOnlyList<SegmentKindTotal> Kinds { get; init; }

    /// <summary>The segments, by heap, then in the runtime's order; empty when they were not read.</summary>
    public required IReadOnlyList<HeapSegment> Segments { get; init; }

    /// <summary>Reads the segments of the managed heap of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    public static SegmentReport Read(DumpSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (session.Runtime is not { } runtime)
        {
            return new SegmentReport
            {
                SchemaVersion = AnalysisReport.CurrentSchemaVersion,
                Tool = ToolInfo.Current,
                Dump = dump,
                Status = AnalysisStatus.Failed,
                ReasonCode = OutcomeReason.NoRuntime,
                Server = null,
                Regions = null,
                Heaps = 0,
                Kinds = [],
                Segments = [],
            };
        }

        ClrHeap heap = runtime.Heap;
        HeapSegment[] segments = [.. heap.Segments.OrderBy(s => s.SubHeap.Index).Select(Describe)];
        return new SegmentReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = RetainedAnalysis.StatusOf(dump, measured: true),
            ReasonCode = null,
            Server = heap.IsServer,
            Regions = heap.SubHeaps.Any(h => h.HasRegions),
            Heaps = heap.SubHeaps.Length,
            Kinds =
            [
                .. segments.GroupBy(s => s.Kind).OrderBy(g => g.Key)
                    .Select(g => new SegmentKindTotal(g.Key, g.Count(), g.Sum(s => s.AllocatedBytes), g.Sum(s => s.CommittedBytes), g.Sum(s => s.ReservedBytes))),
            ],
            Segments = segments,
        };
    }

    private static HeapSegment Describe(ClrSegment segment) => new()
    {
        Address = Hex.Address(segment.Address),
        Heap = segment.SubHeap.Index,
        Kind = segment.Kind switch
        {
            GCSegmentKind.Generation0 => SegmentKind.Gen0,
            GCSegmentKind.Generation1 => SegmentKind.Gen1,
            GCSegmentKind.Generation2 => SegmentKind.Gen2,
            GCSegmentKind.Ephemeral => SegmentKind.Ephemeral,
            GCSegmentKind.Large => SegmentKind.Large,
            GCSegmentKind.Pinned => SegmentKind.Pinned,
            GCSegmentKind.Frozen => SegmentKind.Frozen,
            _ => throw new InvalidDataException($"The runtime lists a heap segment of a kind DumpMiner does not know: {segment.Kind}."),
        },
        Start = Hex.Address(segment.ObjectRange.Start),
        Allocated = Hex.Address(segment.ObjectRange.End),
        Committed = Hex.Address(segment.CommittedMemory.End),
        Reserved = Hex.Address(Math.Max(segment.ReservedMemory.End, segment.CommittedMemory.End)),
        AllocatedBytes = checked((long)segment.ObjectRange.Length),
        CommittedBytes = checked((long)segment.CommittedMemory.Length),
        ReservedBytes = checked((long)(Math.Max(segment.ReservedMemory.End, segment.CommittedMemory.End) - segment.CommittedMemory.Start)),
    };
}

/// <summary>The segments or regions of one kind, on every heap.</summary>
/// <param name="Kind">What they hold.</param>
/// <param name="Count">Number of segments or regions.</param>
/// <param name="AllocatedBytes">Bytes from their first objects to where their objects end, free space between them included.</param>
/// <param name="CommittedBytes">Bytes of memory they have committed.</param>
/// <param name="ReservedBytes">Bytes of address space they have reserved, the committed ones included.</param>
public sealed record SegmentKindTotal(SegmentKind Kind, int Count, long AllocatedBytes, long CommittedBytes, long ReservedBytes);

/// <summary>A segment or region of the managed heap.</summary>
public sealed record HeapSegment
{
    /// <summary>Where the runtime keeps its description of the segment, which names it.</summary>
    public required string Address { get; init; }

    /// <summary>The heap it belongs to, from 0.</summary>
    public required int Heap { get; init; }

    /// <summary>What it holds.</summary>
    public required SegmentKind Kind { get; init; }

    /// <summary>Where its first object starts.</summary>
    public required string Start { get; init; }

    /// <summary>Where its objects end: the next object would be allocated here.</summary>
    public required string Allocated { get; init; }

    /// <summary>Where the memory it has committed ends.</summary>
    public required string Committed { get; init; }

    /// <summary>Where the address space it has reserved ends.</summary>
    public required string Reserved { get; init; }

    /// <summary>Bytes from <see cref="Start"/> to <see cref="Allocated"/>, objects and free space between them.</summary>
    public required long AllocatedBytes { get; init; }

    /// <summary>Bytes of memory it has committed, which count in the process's memory use.</summary>
    public required long CommittedBytes { get; init; }

    /// <summary>Bytes of address space it has reserved, the committed ones included.</summary>
    public required long ReservedBytes { get; init; }
}

/// <summary>What a heap segment holds. New kinds may be added; treat an unknown kind as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<SegmentKind>))]
public enum SegmentKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Generation 0, where small objects are allocated.</summary>
    Gen0,

    /// <summary>Generation 1.</summary>
    Gen1,

    /// <summary>Generation 2, where long-lived small objects end up.</summary>
    Gen2,

    /// <summary>Generations 0 and 1, and possibly part of 2, in one segment, as the heap was before regions (.NET 6 and earlier).</summary>
    Ephemeral,

    /// <summary>The large object heap: objects of 85,000 bytes and more.</summary>
    Large,

    /// <summary>The pinned object heap, of objects allocated pinned (.NET 5 and later).</summary>
    Pinned,

    /// <summary>A frozen segment, such as one of string literals, which the garbage collector never frees or moves.</summary>
    Frozen,
}
