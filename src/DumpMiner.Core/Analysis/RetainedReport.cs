// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>
/// What keeps a dump's live objects alive: the roots and the owners that retain the most bytes, as
/// <c>dumpminer retained --json</c> writes it. See <c>docs/retained-report.md</c>.
/// </summary>
public sealed record RetainedReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the heap was measured and every runtime in the dump was opened; partial when the heap was measured
    /// but another runtime could not be opened, or a damaged dump lost part of the heap, so the numbers are too low; failed
    /// when the heap was not measured. <see cref="ReasonCode"/> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Which roots and owners are listed.</summary>
    public required RetainedThresholds Thresholds { get; init; }

    /// <summary>The live heap; null when it was not measured.</summary>
    public required RetainedHeap? Heap { get; init; }

    /// <summary>The roots that retain at least <see cref="RetainedThresholds.MinBytes"/>; null when the heap was not measured.</summary>
    public required RetainedRoots? Roots { get; init; }

    /// <summary>The owners that retain at least <see cref="RetainedThresholds.MinBytes"/>; null when the heap was not measured.</summary>
    public required RetainedOwners? Owners { get; init; }

    /// <summary>How long it took. Not deterministic: ignore it when comparing reports.</summary>
    public required RetainedTiming Timing { get; init; }
}

/// <summary>Which roots, owners or freed types a report lists.</summary>
/// <param name="Top">Most items listed in each list; 0 for all.</param>
/// <param name="MinBytes">Fewest bytes for an item to be listed: retained bytes for a root or an owner, freed bytes for a type.</param>
public sealed record RetainedThresholds(int Top, long MinBytes);

/// <summary>The live objects of a heap: those that a static or thread-static field, a GC handle, a thread's stack or the finalization queue keeps alive.</summary>
/// <param name="LiveObjects">Number of live objects.</param>
/// <param name="LiveBytes">Bytes of the live objects.</param>
/// <param name="RootCount">
/// Number of roots: each static field (per application domain), each thread's value of a thread-static field and each GC
/// handle is a root, and so is each thread's stack and the finalization queue. Handles of the same kind to the same object
/// count once.
/// </param>
/// <param name="SharedBytes">Bytes that several roots keep alive and no single root does.</param>
public sealed record RetainedHeap(long LiveObjects, long LiveBytes, int RootCount, long SharedBytes);

/// <summary>Roots, largest retained size first.</summary>
/// <param name="Total">Number of roots that retain at least the minimum.</param>
/// <param name="Skip">Number of roots before the first of <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether roots follow the last of <see cref="Items"/>.</param>
/// <param name="Items">The roots listed.</param>
public sealed record RetainedRoots(int Total, int Skip, bool Truncated, IReadOnlyList<RetainedRoot> Items);

/// <summary>A root and the bytes that it alone keeps alive.</summary>
/// <param name="Kind">The kind of root.</param>
/// <param name="Name">
/// <c>Namespace.Type.Field</c> for a static or thread-static field, the handle's kind and target type for a GC handle,
/// the thread for a stack. Not unique: a static field of each application domain, a thread-static field's value on each
/// thread, and handles of the same kind to objects of the same type, share a name.
/// </param>
/// <param name="RetainedBytes">Bytes that would be freed if this root no longer referenced anything.</param>
public sealed record RetainedRoot(RootKind Kind, string Name, long RetainedBytes);

/// <summary>Owners, largest retained size first, then by signature.</summary>
/// <param name="SignatureVersion">
/// How the signatures were computed. Signatures of two reports can be compared only when this is the same.
/// </param>
/// <param name="Total">Number of owners that retain at least the minimum.</param>
/// <param name="Skip">Number of owners before the first of <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether owners follow the last of <see cref="Items"/>.</param>
/// <param name="Items">The owners listed. An owner's parent is listed before it, on this page or an earlier one.</param>
public sealed record RetainedOwners(string SignatureVersion, int Total, int Skip, bool Truncated, IReadOnlyList<RetainedOwner> Items);

/// <summary>
/// A root and a chain of types by which it keeps objects alive, found by grouping the dominator tree of the heap by
/// path. Owners nest: the bytes of an owner include those of the owners below it.
/// </summary>
/// <param name="Signature">
/// Address-free key of the owner, 16 hex digits: the same for the same ownership in another dump of the same program,
/// as long as <see cref="RetainedOwners.SignatureVersion"/> is the same.
/// </param>
/// <param name="Parent">The signature of the owner one step up; null for an owner a root holds directly.</param>
/// <param name="Root">The root the chain starts from.</param>
/// <param name="Steps">The chain of types from the root to this owner, one step per owner.</param>
/// <param name="RetainedBytes">Bytes that this owner keeps alive: its own objects and those of the owners below it.</param>
/// <param name="ShallowBytes">Bytes of this owner's own objects.</param>
/// <param name="ObjectCount">Number of this owner's own objects.</param>
public sealed record RetainedOwner(string Signature, string? Parent, OwnerRoot Root, IReadOnlyList<OwnerStep> Steps, long RetainedBytes, long ShallowBytes, long ObjectCount);

/// <summary>The root an owner's chain starts from.</summary>
/// <param name="Kind">
/// The kind of root; <c>multiple</c> when several roots keep the objects alive and none of them alone does.
/// </param>
/// <param name="Name">The root's name; null for a stack (the owner spans threads) and for several roots.</param>
public sealed record OwnerRoot(RootKind Kind, string? Name);

/// <summary>One step of an owner's chain.</summary>
/// <param name="Type">The type of the step's first object, as the dump names it.</param>
/// <param name="Field">
/// The field of the previous step's object that references it; null for the first step, an array element, or an
/// object the previous step reaches only through others.
/// </param>
public sealed record OwnerStep(string Type, string? Field);

/// <summary>How long a retained report took, in milliseconds.</summary>
/// <param name="TotalMs">From opening the heap to the report.</param>
/// <param name="GraphMs">Walking the heap, building the reference graph and computing dominators; null when the heap was not measured.</param>
/// <param name="DominatorsMs">Computing retained sizes and owners and listing them; null when the heap was not measured.</param>
public sealed record RetainedTiming(double TotalMs, double? GraphMs, double? DominatorsMs);

/// <summary>Which roots and owners to list in a <see cref="RetainedReport"/>.</summary>
public sealed record RetainedOptions
{
    /// <summary>Default <see cref="MinBytes"/>: 1 MiB.</summary>
    public const long DefaultMinBytes = 1 << 20;

    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 50;

    /// <summary>Roots and owners left out before those listed, the largest; as many of each.</summary>
    public int Skip { get; init; }

    /// <summary>Most roots and most owners listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    /// <summary>Fewest retained bytes for a root or an owner to be listed.</summary>
    public long MinBytes { get; init; } = DefaultMinBytes;
}
