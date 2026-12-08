// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// The result of analysing a dump: the verdict, the findings and their evidence, and what every rule concluded.
/// Published as a JSON Schema (<c>schemas/{version}/analysis-report.schema.json</c>); see <c>docs/analysis-report.md</c>.
/// </summary>
public sealed record AnalysisReport
{
    /// <summary>Schema version this library writes.</summary>
    public const string CurrentSchemaVersion = "0.2";

    /// <summary>
    /// Version of the report format, "MAJOR.MINOR". Before 1.0 a minor version may make breaking changes;
    /// from 1.0 on, minor versions only add properties and enum values.
    /// </summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump that was analysed.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>Whether every selected rule ran to a conclusion.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>One-sentence conclusion built from the findings by fixed templates, never by a model.</summary>
    public required Verdict Verdict { get; init; }

    /// <summary>Problems and facts the rules found, in the order the rules ran.</summary>
    public required IReadOnlyList<Finding> Findings { get; init; }

    /// <summary>Cause-and-effect links between findings.</summary>
    public required IReadOnlyList<CausalLink> Links { get; init; }

    /// <summary>Evidence cited by findings, rule results and message arguments, keyed by evidence ID (<c>E1</c>, <c>E2</c>, ...).</summary>
    public required IReadOnlyDictionary<string, Evidence> Evidence { get; init; }

    /// <summary>One entry per selected rule, including rules that ruled their problem out.</summary>
    public required IReadOnlyList<RuleRun> Rules { get; init; }

    /// <summary>How long the analysis took. Not deterministic: ignore it when comparing reports.</summary>
    public required AnalysisTiming Timing { get; init; }
}

/// <summary>Name and version of the tool that wrote a report.</summary>
public sealed record ToolInfo
{
    /// <summary>Tool name, <c>DumpMiner</c>.</summary>
    public required string Name { get; init; }

    /// <summary>Tool version, including the source revision when known.</summary>
    public required string Version { get; init; }

    /// <summary>This build of DumpMiner.</summary>
    public static ToolInfo Current { get; } = new()
    {
        Name = "DumpMiner",
        Version = typeof(ToolInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown",
    };
}

/// <summary>Whether an analysis covered everything that was asked of it.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<AnalysisStatus>))]
public enum AnalysisStatus
{
    /// <summary>
    /// Every selected rule found its problem, ruled it out, does not apply to this dump, or was skipped by the cost
    /// limit, and every runtime in the dump was opened.
    /// </summary>
    Complete,

    /// <summary>
    /// A rule failed, was cancelled or was inconclusive, so its problem is neither confirmed nor ruled out; or a
    /// runtime in the dump could not be opened, so only another one was analysed.
    /// </summary>
    Partial,

    /// <summary>No rule could run, for example because no .NET runtime in the dump could be opened.</summary>
    Failed,
}

/// <summary>The conclusion of an analysis.</summary>
public sealed record Verdict
{
    /// <summary>How firm the conclusion is.</summary>
    public required VerdictKind Kind { get; init; }

    /// <summary>The conclusion as one or two sentences.</summary>
    public required string Text { get; init; }

    /// <summary>The findings the verdict is built from, most important first.</summary>
    public required IReadOnlyList<string> FindingIds { get; init; }
}

/// <summary>How firm a verdict is.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<VerdictKind>))]
public enum VerdictKind
{
    /// <summary>A cause was found with high confidence.</summary>
    Diagnosed,

    /// <summary>
    /// Findings exist, but none is a cause with high confidence, and the verdict names the best candidate; or there is
    /// no finding, but some rules did not decide, because they were inconclusive, failed or were cancelled, and the
    /// verdict says why.
    /// </summary>
    Inconclusive,

    /// <summary>
    /// No rule found its problem, and every rule that ran decided: none was inconclusive, failed or was cancelled. This
    /// does not mean the process was healthy, only that the problems the rules look for were ruled out, cannot occur or
    /// were not checked by the caller's choice; the text says which.
    /// </summary>
    NoFindings,

    /// <summary>The dump could not be analysed; the text says why.</summary>
    NotAnalyzed,
}

/// <summary>Durations of an analysis, in milliseconds from its start.</summary>
public sealed record AnalysisTiming
{
    /// <summary>Time to open the dump and its runtime.</summary>
    public required double OpenMs { get; init; }

    /// <summary>Time until the first finding was reported; null when there is none.</summary>
    public double? FirstFindingMs { get; init; }

    /// <summary>Time until the first verdict, at the end of the first stage of rules that ran; null when no stage completed.</summary>
    public double? FirstVerdictMs { get; init; }

    /// <summary>Time for the whole analysis.</summary>
    public required double TotalMs { get; init; }

    /// <summary>Time each rule took, keyed by rule ID; rules that did not run are not listed.</summary>
    public required IReadOnlyDictionary<string, double> RuleMs { get; init; }
}
