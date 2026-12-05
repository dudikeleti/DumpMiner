// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>What a dump contains, as <c>dumpminer info --json</c> writes it.</summary>
public sealed record DumpInfo
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The dump, as the <c>dump</c> property of the analysis report describes it.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>Creates the document of the current version.</summary>
    public static DumpInfo Create(DumpSummary dump) => new() { SchemaVersion = AnalysisReport.CurrentSchemaVersion, Dump = dump };
}
