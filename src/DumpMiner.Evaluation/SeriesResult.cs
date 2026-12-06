// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Diff;

namespace DumpMiner.Evaluation;

/// <summary>How the diff did on the series cases of the corpus.</summary>
public sealed record SeriesEvaluation
{
    /// <summary>Number of series cases.</summary>
    public required int Cases { get; init; }

    /// <summary>Series cases whose every dump was compared.</summary>
    public required int Compared { get; init; }

    /// <summary>
    /// Series cases with a dump that could not be compared, so the diff could not rule growth out; they are left out of
    /// every count below.
    /// </summary>
    public required int Partial { get; init; }

    /// <summary>Series cases whose diff failed; they are left out of every count below.</summary>
    public required int Failed { get; init; }

    /// <summary>Compared series in which something grows (problem other than <c>none</c>).</summary>
    public required int GrowthSeries { get; init; }

    /// <summary>Growth series in which every labelled type is growing.</summary>
    public required int GrowthFound { get; init; }

    /// <summary>Growth series in which every labelled type is the first growing type.</summary>
    public required int LabelledFirst { get; init; }

    /// <summary>
    /// Growth series in which the owner chain that holds every labelled field is the first growing chain
    /// (<c>ownerRank</c> 1).
    /// </summary>
    public required int LabelledOwnerFirst { get; init; }

    /// <summary>Compared traps: series in which nothing grows.</summary>
    public required int TrapSeries { get; init; }

    /// <summary>Traps in which the diff reported at least one growing type or owner: false positives.</summary>
    public required int TrapsWithGrowth { get; init; }

    /// <summary>Each series case, by case ID.</summary>
    public required IReadOnlyList<SeriesResult> Results { get; init; }
}

/// <summary>How the diff of one series case compares with its labels.</summary>
public sealed record SeriesResult
{
    /// <summary>Case ID.</summary>
    public required string Case { get; init; }

    /// <summary>Series name.</summary>
    public required string Series { get; init; }

    /// <summary>What grows in the series; <c>none</c> for traps.</summary>
    public required string Problem { get; init; }

    /// <summary>Operating system the dumps were taken on.</summary>
    public required string Os { get; init; }

    /// <summary>Target framework of the series.</summary>
    public required string TargetFramework { get; init; }

    /// <summary>
    /// <c>complete</c> when every dump was compared, <c>partial</c> when a dump could not be, <c>failed</c> when the diff
    /// failed and <c>error</c> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>The diff's verdict; null when the diff failed.</summary>
    public required DiffVerdictKind? Verdict { get; init; }

    /// <summary>The growing types the diff reported, in its order: the type that gained the most first.</summary>
    public required IReadOnlyList<string> GrowingTypes { get; init; }

    /// <summary>
    /// The growing owner chains the diff reported, in its order, each as its top owner: its root, then the types of its
    /// steps (the first and last of a long chain). A chain is a growing owner whose parent is not growing, with the
    /// growing owners below it. Empty when owners were not compared.
    /// </summary>
    public required IReadOnlyList<string> GrowingOwners { get; init; }

    /// <summary>Each labelled growth with where the diff ranked it.</summary>
    public required IReadOnlyList<GrowthResult> Expected { get; init; }

    /// <summary>Why the diff failed; null when it did not.</summary>
    public required string? Error { get; init; }
}

/// <summary>A labelled growth and where the diff ranked it.</summary>
public sealed record GrowthResult
{
    /// <summary>What grows, such as <c>memory-leak</c>.</summary>
    public required string Problem { get; init; }

    /// <summary>The labelled subjects: the types that grow and the field that holds them.</summary>
    public required IReadOnlyList<Subject> Subjects { get; init; }

    /// <summary>
    /// Position of the labelled type among the growing types, from 1, the lowest of several; null when one is not
    /// growing. Only type subjects count here; the field that holds them is ranked by <c>ownerRank</c>.
    /// </summary>
    public required int? Rank { get; init; }

    /// <summary>Whether every labelled type is growing; false when the growth names no type.</summary>
    public required bool Found { get; init; }

    /// <summary>
    /// Position, from 1, of the growing owner chain that holds the labelled field among the growing chains: the best
    /// chain that holds it, and the lowest of several fields; null when a field is held by no growing owner or the growth
    /// names no field. A chain holds a field when one of its owners is rooted in that static field, or has a step that
    /// the previous step's type references by that field (<c>Namespace.Type.Field</c>).
    /// </summary>
    public required int? OwnerRank { get; init; }
}
