// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>The published JSON Schema (draft 2020-12) of <see cref="AnalysisReport"/>.</summary>
public static class AnalysisReportSchema
{
    /// <summary>The schema's <c>$id</c>, where the latest version is published.</summary>
    public const string Id = "https://raw.githubusercontent.com/dudikeleti/DumpMiner/master/schemas/analysis-report.schema.json";

    private const string ResourceName = "DumpMiner.analysis-report.schema.json";

    /// <summary>Opens the schema of the report version this library writes.</summary>
    public static Stream Open() =>
        typeof(AnalysisReportSchema).Assembly.GetManifestResourceStream(ResourceName)
        ?? throw new InvalidOperationException($"The embedded resource {ResourceName} is missing from the build.");
}
