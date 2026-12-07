// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>
/// Why one object of a dump's managed heap is alive: each root that reaches it, with a shortest chain of references
/// from the root to it, as <c>dumpminer roots --json</c> writes it.
/// </summary>
public sealed record RootPathReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the roots were searched and every runtime in the dump was opened; partial when they were searched
    /// but another runtime could not be opened; failed when a heap walk cannot see the dump's heap, with
    /// <see cref="ReasonCode"/> saying why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the roots were not searched; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The object; null when the roots were not searched.</summary>
    public required HeapObject? Target { get; init; }

    /// <summary>
    /// Whether a root reaches the object. One that none reaches is garbage: a collection of its generation reclaims it,
    /// after running its finalizer if it has one, unless it is in a frozen segment, which is never collected. Null when
    /// the roots were not searched.
    /// </summary>
    public required bool? Live { get; init; }

    /// <summary>
    /// Number of threads whose stacks could not be read: an object only their locals hold reads as not live. Null when
    /// the roots were not searched.
    /// </summary>
    public required int? UnscannedThreadStacks { get; init; }

    /// <summary>The roots that reach the object, nearest first; null when the roots were not searched.</summary>
    public required RootPaths? Roots { get; init; }
}

/// <summary>The roots that reach an object.</summary>
/// <param name="Total">Number of roots that reach it. A thread's stack and the finalization queue count as one root each.</param>
/// <param name="Truncated">Whether roots follow the last of <see cref="Items"/>.</param>
/// <param name="Items">
/// For each root listed, a shortest chain from it to the object: shortest first, then by root kind and name.
/// </param>
public sealed record RootPaths(int Total, bool Truncated, IReadOnlyList<RootPath> Items);

/// <summary>A shortest chain of references from a root to an object.</summary>
public sealed record RootPath
{
    /// <summary>The root.</summary>
    public required PathRoot Root { get; init; }

    /// <summary>Number of objects on the chain, from the one the root references to the object itself.</summary>
    public required int Length { get; init; }

    /// <summary>
    /// The objects on the chain, each with the field of the one before that references it, as object-path evidence
    /// lists them. A chain longer than the steps asked for lists those nearest the root, then those nearest the object.
    /// </summary>
    public required IReadOnlyList<PathStep> Steps { get; init; }

    /// <summary>
    /// When steps were left out, how many of <see cref="Steps"/> come before them; null when every step is listed.
    /// </summary>
    public required int? OmittedAfter { get; init; }

    /// <summary>
    /// The chain's owner signature, computed from all of its steps as for object-path evidence: a finding's path from
    /// the same root through the same types has the same signature, in this dump and in another.
    /// </summary>
    public required string Signature { get; init; }
}

/// <summary>How much of the roots of an object a <see cref="RootPathReport"/> lists.</summary>
public sealed record RootPathOptions
{
    /// <summary>Default <see cref="MaxPaths"/>.</summary>
    public const int DefaultMaxPaths = 10;

    /// <summary>Default <see cref="MaxSteps"/>.</summary>
    public const int DefaultMaxSteps = 30;

    /// <summary>Most roots listed, each with its chain; 0 for all.</summary>
    public int MaxPaths { get; init; } = DefaultMaxPaths;

    /// <summary>Most steps listed of each chain; 0 for all.</summary>
    public int MaxSteps { get; init; } = DefaultMaxSteps;

    internal static void Validate(RootPathOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxPaths);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxSteps);
    }
}
