// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Serialization;

namespace DumpMiner.Diff;

/// <summary>
/// What grew between dumps of one process: the live objects of each type in every dump, what keeps them alive, and
/// which types and owners grew over the whole series. Only live objects count, so garbage the collector has not freed
/// yet is never growth.
/// </summary>
public sealed record DiffReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>Whether every dump was compared.</summary>
    public required DiffStatus Status { get; init; }

    /// <summary>One-sentence conclusion built by fixed templates, never by a model.</summary>
    public required DiffVerdict Verdict { get; init; }

    /// <summary>
    /// Whether every dump is of the same process, by process ID; null when a dump does not record it. Growth between
    /// dumps of different processes can be a difference between the processes.
    /// </summary>
    public required bool? SameProcess { get; init; }

    /// <summary>How much a type or an owner must grow to count as growing.</summary>
    public required DiffThresholds Thresholds { get; init; }

    /// <summary>The dumps, in the order given, which is taken as the order they were written in.</summary>
    public required IReadOnlyList<DiffDump> Dumps { get; init; }

    /// <summary>The types whose live objects changed between the compared dumps.</summary>
    public required TypeChanges Types { get; init; }

    /// <summary>
    /// The owners whose retained objects changed between the compared dumps: which roots and chains of types keep the
    /// growth alive. Null when owners were not measured in every compared dump: with <c>--no-owners</c>, when no dump was
    /// compared, or when a dump's owners could not be measured, which its note says.
    /// </summary>
    public required OwnerChanges? Owners { get; init; }

    /// <summary>How long the comparison took.</summary>
    public required DiffTiming Timing { get; init; }
}

/// <summary>
/// Whether every dump of a diff was compared. Unlike the analysis report's status there is no <c>failed</c>: a diff that
/// cannot run at all writes an error report instead.
/// </summary>
[JsonConverter(typeof(KebabCaseEnumConverter<DiffStatus>))]
public enum DiffStatus
{
    /// <summary>Every dump was compared.</summary>
    Complete,

    /// <summary>
    /// A dump could not be compared; <c>dumps[].reasonCode</c> says why. The other dumps were compared, unless fewer than
    /// two could be, and the verdict says what that leaves open.
    /// </summary>
    Partial,
}

/// <summary>The conclusion of a diff.</summary>
public sealed record DiffVerdict
{
    /// <summary>What the diff concluded.</summary>
    public required DiffVerdictKind Kind { get; init; }

    /// <summary>The conclusion as a sentence, with the evidence it rests on.</summary>
    public required string Text { get; init; }

    /// <summary>
    /// The same sentence with each size as an exact number of bytes, such as 16,864,768 bytes for 16.1 MiB, for a viewer
    /// that shows sizes as SOS prints them; null when the sentence gives no size.
    /// </summary>
    public string? ExactText { get; init; }
}

/// <summary>What a diff concluded.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<DiffVerdictKind>))]
public enum DiffVerdictKind
{
    /// <summary>At least one type or owner grew by the thresholds over the compared dumps.</summary>
    Growth,

    /// <summary>Every dump was compared and no type or owner grew by the thresholds.</summary>
    NoGrowth,

    /// <summary>
    /// No type or owner grew among the dumps that could be compared, but a dump could not be, so growth is not ruled out.
    /// </summary>
    Inconclusive,
}

/// <summary>
/// How much a type or an owner must grow to count as growing: in every interval between compared dumps, by the threshold
/// divided by the number of intervals, so by the whole threshold over the series. A rise in only some intervals, such as
/// a cache that fills and then stays full, is not growth.
/// </summary>
public sealed record DiffThresholds
{
    /// <summary>Bytes of live objects a type, or an owner, must gain over the series, its share in every interval.</summary>
    public required long MinBytes { get; init; }

    /// <summary>Live objects a type, or an owner, must gain over the series, its share in every interval.</summary>
    public required long MinCount { get; init; }
}

/// <summary>One dump of a diff.</summary>
public sealed record DiffDump
{
    /// <summary>The dump, as the <c>dump</c> property of the analysis report describes it.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>The ID of the dumped process; null when the dump does not record it.</summary>
    public required int? ProcessId { get; init; }

    /// <summary>Whether the live objects of this dump were counted and compared.</summary>
    public required bool Compared { get; init; }

    /// <summary>Number of live objects; null when the dump was not compared.</summary>
    public required long? LiveObjects { get; init; }

    /// <summary>Bytes of the live objects; null when the dump was not compared.</summary>
    public required long? LiveBytes { get; init; }

    /// <summary>
    /// Threads whose stacks are not in the dump, so objects only they hold were not counted; null when the dump was not
    /// compared.
    /// </summary>
    public required int? UnscannedStacks { get; init; }

    /// <summary>Why the dump was not compared; null when it was.</summary>
    public required NotComparedReason? ReasonCode { get; init; }

    /// <summary>
    /// Why the dump was not compared and how to get one that can be, or what its count misses, as sentences; null when
    /// there is nothing to say.
    /// </summary>
    public required string? Note { get; init; }
}

/// <summary>Why a dump of a diff was not compared.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<NotComparedReason>))]
public enum NotComparedReason
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>No .NET runtime in the dump could be opened.</summary>
    NoRuntime,

    /// <summary>The dump does not hold the whole managed heap, or was written during a garbage collection, so a heap walk can miss objects.</summary>
    HeapNotInDump,

    /// <summary>The heap walk failed; the note gives the error.</summary>
    HeapWalkFailed,

    /// <summary>The dump opened, but part of its heap is lost, as when the file was copied in part, so its counts would be too low.</summary>
    DumpDamaged,
}

/// <summary>A list of type changes that may be cut to a page of them, the largest ones by default.</summary>
public sealed record TypeChanges
{
    /// <summary>Number of types whose live count or bytes changed between the compared dumps.</summary>
    public required int Total { get; init; }

    /// <summary>Number of those types, in the order of <c>items</c>, before the first one listed; at most <c>total</c>.</summary>
    public required int Skip { get; init; }

    /// <summary>
    /// Whether changed types follow those listed: <c>skip</c> and the number of <c>items</c> add up to less than
    /// <c>total</c>.
    /// </summary>
    public required bool Truncated { get; init; }

    /// <summary>
    /// The changed types: growing ones first, by bytes gained, then objects gained, largest first; then the others by
    /// the size of the change in bytes, then in objects, largest first; ties by name.
    /// </summary>
    public required IReadOnlyList<TypeChange> Items { get; init; }
}

/// <summary>How the live objects of one type changed over the dumps.</summary>
public sealed record TypeChange
{
    /// <summary>Full type name. Types of the same name from several modules are counted together.</summary>
    public required string Type { get; init; }

    /// <summary>Live objects of the type in each dump, in the order of <c>dumps</c>; null for a dump that was not compared.</summary>
    public required IReadOnlyList<long?> Counts { get; init; }

    /// <summary>Bytes of those objects in each dump; null for a dump that was not compared.</summary>
    public required IReadOnlyList<long?> Bytes { get; init; }

    /// <summary>Objects gained from the first compared dump to the last; negative when they fell.</summary>
    public required long CountDelta { get; init; }

    /// <summary>Bytes gained from the first compared dump to the last; negative when they fell.</summary>
    public required long BytesDelta { get; init; }

    /// <summary>How the bytes moved from each compared dump to the next.</summary>
    public required Trend BytesTrend { get; init; }

    /// <summary>How the count moved from each compared dump to the next.</summary>
    public required Trend CountTrend { get; init; }

    /// <summary>
    /// Whether the type grew: its bytes rose in every interval by at least <c>thresholds.minBytes</c> divided by the
    /// number of intervals, or its count did so by <c>thresholds.minCount</c>.
    /// </summary>
    public required bool Growing { get; init; }
}

/// <summary>A list of owner changes that may be cut to a page of them, the largest ones by default.</summary>
public sealed record OwnerChanges
{
    /// <summary>
    /// How the signatures were computed, as in the retained report: signatures of two reports compare only when this is
    /// the same.
    /// </summary>
    public required string SignatureVersion { get; init; }

    /// <summary>Number of owners whose retained count or bytes changed between the compared dumps.</summary>
    public required int Total { get; init; }

    /// <summary>Number of those owners, in the order of <c>items</c>, before the first one listed; at most <c>total</c>.</summary>
    public required int Skip { get; init; }

    /// <summary>
    /// Whether changed owners follow those listed: <c>skip</c> and the number of <c>items</c> add up to less than
    /// <c>total</c>.
    /// </summary>
    public required bool Truncated { get; init; }

    /// <summary>
    /// The changed owners: growing ones first, by bytes gained, then objects gained, largest first; then the others by
    /// the size of the change in bytes, then in objects, largest first; ties by fewer steps, then by signature. An owner
    /// keeps alive what the owners below it do, so the growth of an owner also shows in the owners above it, which
    /// usually come before it; <c>parent</c> links them.
    /// </summary>
    public required IReadOnlyList<OwnerChange> Items { get; init; }
}

/// <summary>
/// How the objects that one owner keeps alive changed over the dumps. An owner is a root and a chain of types by which
/// it keeps objects alive, as in the retained report, and is matched between dumps by its signature.
/// </summary>
public sealed record OwnerChange
{
    /// <summary>
    /// Address-free key of the owner, 16 hex digits: the same for the same ownership in every dump of the program.
    /// </summary>
    public required string Signature { get; init; }

    /// <summary>
    /// The signature of the owner one step up; null for an owner a root holds directly. The parent is not listed when it
    /// did not change, or when it is on another page of the list or past its end; its signature names it on every page.
    /// </summary>
    public required string? Parent { get; init; }

    /// <summary>The root the chain starts from.</summary>
    public required OwnerRoot Root { get; init; }

    /// <summary>The chain of types from the root to this owner, one step per owner.</summary>
    public required IReadOnlyList<OwnerStep> Steps { get; init; }

    /// <summary>
    /// Objects the owner keeps alive in each dump, its own and those of the owners below it (unlike the retained report's
    /// <c>objectCount</c>, its own only), in the order of <c>dumps</c>; 0 where it does not occur; null for a dump that
    /// was not compared.
    /// </summary>
    public required IReadOnlyList<long?> Counts { get; init; }

    /// <summary>Bytes of those objects in each dump; null for a dump that was not compared.</summary>
    public required IReadOnlyList<long?> Bytes { get; init; }

    /// <summary>Objects gained from the first compared dump to the last; negative when they fell.</summary>
    public required long CountDelta { get; init; }

    /// <summary>Bytes gained from the first compared dump to the last; negative when they fell.</summary>
    public required long BytesDelta { get; init; }

    /// <summary>How the bytes moved from each compared dump to the next.</summary>
    public required Trend BytesTrend { get; init; }

    /// <summary>How the count moved from each compared dump to the next.</summary>
    public required Trend CountTrend { get; init; }

    /// <summary>
    /// Whether the owner grew: its bytes rose in every interval by at least <c>thresholds.minBytes</c> divided by the
    /// number of intervals, or its count did so by <c>thresholds.minCount</c>.
    /// </summary>
    public required bool Growing { get; init; }
}

/// <summary>How a value moved over a series of dumps.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<Trend>))]
public enum Trend
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>It rose from every dump to the next.</summary>
    Grew,

    /// <summary>It fell from every dump to the next.</summary>
    Shrank,

    /// <summary>It is the same in every dump.</summary>
    Unchanged,

    /// <summary>It did not move the same way in every interval.</summary>
    Mixed,
}

/// <summary>How long a diff took.</summary>
public sealed record DiffTiming
{
    /// <summary>Milliseconds from start to the finished report.</summary>
    public required long TotalMs { get; init; }

    /// <summary>Milliseconds spent opening and counting each dump, in the order of <c>dumps</c>.</summary>
    public required IReadOnlyList<long> DumpMs { get; init; }
}
