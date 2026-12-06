// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Evaluation;

/// <summary>The ground truth of one series case, read from its <c>series.json</c> (see <c>corpus/README.md</c>).</summary>
/// <param name="SchemaVersion">Version of the series labels format.</param>
/// <param name="Case">Case ID, unique in the corpus, such as <c>steady-state.net11.0</c>.</param>
/// <param name="Series">The series the case reproduces; <c>problem</c> is <c>none</c> for traps.</param>
/// <param name="Steps">The dumps taken after each step, oldest first.</param>
/// <param name="AfterFix">The dump taken after the fix was applied to the same process; null when the series has no fix.</param>
/// <param name="Grown">What a correct diff of the step dumps reports as growing; empty for traps.</param>
/// <param name="Dump">Where the dumps were taken.</param>
/// <param name="Runtime">The runtime the series ran on.</param>
public sealed record SeriesLabels(
    int SchemaVersion,
    string Case,
    ScenarioLabel Series,
    IReadOnlyList<StepLabel> Steps,
    StepLabel? AfterFix,
    IReadOnlyList<LabelledFinding> Grown,
    SeriesDumpLabel Dump,
    RuntimeLabel Runtime);

/// <summary>One dump of a series.</summary>
/// <param name="File">File name, relative to the case folder.</param>
public sealed record StepLabel(string File);

/// <summary>Where the dumps of a series were taken.</summary>
/// <param name="Os">Operating system: <c>linux</c>, <c>windows</c> or <c>macos</c>.</param>
public sealed record SeriesDumpLabel(string Os);

/// <summary>One series case of a labelled corpus: dumps of one process over time and their ground truth.</summary>
/// <param name="Directory">Folder of the case.</param>
/// <param name="Labels">The case's labels.</param>
public sealed record SeriesCase(string Directory, SeriesLabels Labels)
{
    /// <summary>Full paths of the step dumps, oldest first.</summary>
    public IReadOnlyList<string> StepPaths => [.. Labels.Steps.Select(s => Path.Combine(Directory, s.File))];

    /// <summary>Full path of the dump taken after the fix; null when the series has none.</summary>
    public string? AfterFixPath => Labels.AfterFix is { } afterFix ? Path.Combine(Directory, afterFix.File) : null;
}
