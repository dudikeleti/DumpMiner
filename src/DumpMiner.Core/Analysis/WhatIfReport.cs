// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>
/// What the GC would free if some references were gone, and who would keep the rest alive, as
/// <c>dumpminer whatif --json</c> writes it. See <c>docs/whatif-report.md</c>.
/// </summary>
public sealed record WhatIfReport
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

    /// <summary>Which freed types and owners are listed.</summary>
    public required RetainedThresholds Thresholds { get; init; }

    /// <summary>The cuts, in the order given.</summary>
    public required IReadOnlyList<WhatIfCut> Cuts { get; init; }

    /// <summary>The live heap as the dump has it; null when the heap was not measured.</summary>
    public required HeapTotals? Before { get; init; }

    /// <summary>The live heap without the cut references; null when the heap was not measured.</summary>
    public required HeapTotals? After { get; init; }

    /// <summary>The objects that only the cut references kept alive; null when the heap was not measured.</summary>
    public required FreedObjects? Freed { get; init; }

    /// <summary>
    /// The owners of the live heap without the cut references, as in a retained report; null when the heap was not
    /// measured.
    /// </summary>
    public required RetainedOwners? Owners { get; init; }

    /// <summary>How long it took. Not deterministic: ignore it when comparing reports.</summary>
    public required WhatIfTiming Timing { get; init; }
}

/// <summary>A cut and what it matched.</summary>
/// <param name="Cut">The cut, as <c>root:</c>, <c>field:</c> or <c>owner:</c> text.</param>
/// <param name="MatchedReferences">
/// Number of references it names: for a root cut, the roots of that name. A reference that several cuts name counts in
/// each and is removed once. Null when the heap was not measured.
/// </param>
public sealed record WhatIfCut(string Cut, long? MatchedReferences);

/// <summary>The size of a live heap.</summary>
/// <param name="LiveObjects">Number of live objects.</param>
/// <param name="LiveBytes">Bytes of the live objects.</param>
public sealed record HeapTotals(long LiveObjects, long LiveBytes);

/// <summary>The objects that the cuts would free.</summary>
/// <param name="Objects">Number of objects.</param>
/// <param name="Bytes">Their bytes: the live bytes before less the live bytes after.</param>
/// <param name="Types">The types with the most freed bytes.</param>
public sealed record FreedObjects(long Objects, long Bytes, FreedTypes Types);

/// <summary>Freed types, most bytes first, then by name.</summary>
/// <param name="Total">Number of types with at least the minimum of freed bytes.</param>
/// <param name="Skip">Number of types before the first of <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether types follow the last of <see cref="Items"/>.</param>
/// <param name="Items">The types listed.</param>
public sealed record FreedTypes(int Total, int Skip, bool Truncated, IReadOnlyList<FreedType> Items);

/// <summary>The freed objects of one type.</summary>
/// <param name="Type">The type, as the dump names it.</param>
/// <param name="Objects">Number of freed objects of the type.</param>
/// <param name="Bytes">Their bytes.</param>
public sealed record FreedType(string Type, long Objects, long Bytes);

/// <summary>How long a what-if report took, in milliseconds.</summary>
/// <param name="TotalMs">From opening the heap to the report.</param>
/// <param name="GraphMs">Walking the heap, building the reference graph and computing its dominators; null when the heap was not measured.</param>
/// <param name="WhatIfMs">Matching the cuts and computing the heap without them; null when the heap was not measured.</param>
public sealed record WhatIfTiming(double TotalMs, double? GraphMs, double? WhatIfMs);
