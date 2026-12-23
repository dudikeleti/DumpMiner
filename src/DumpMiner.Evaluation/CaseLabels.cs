// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Evaluation;

/// <summary>The ground truth of one corpus case, read from its <c>labels.json</c> (see <c>corpus/README.md</c>).</summary>
/// <param name="SchemaVersion">Version of the labels format.</param>
/// <param name="Case">Case ID, unique in the corpus, such as <c>deadlock.net11.0</c>.</param>
/// <param name="Scenario">The scenario the case reproduces.</param>
/// <param name="Expected">Findings a correct analysis must report.</param>
/// <param name="Tolerated">Findings that are true of the dump but not required.</param>
/// <param name="Dump">The dump file and where it was taken.</param>
/// <param name="Runtime">The runtime the scenario ran on.</param>
public sealed record CaseLabels(
    int SchemaVersion,
    string Case,
    ScenarioLabel Scenario,
    IReadOnlyList<LabelledFinding> Expected,
    IReadOnlyList<LabelledFinding> Tolerated,
    DumpLabel Dump,
    RuntimeLabel Runtime);

/// <summary>The scenario a case reproduces.</summary>
/// <param name="Name">Scenario name, such as <c>deadlock</c>.</param>
/// <param name="Problem">Main problem category; <c>none</c> for control and trap cases.</param>
public sealed record ScenarioLabel(string Name, string Problem)
{
    /// <summary>For a trap, the problems it is built to be mistaken for; empty otherwise, and in labels written before it existed.</summary>
    public IReadOnlyList<string> TrapFor { get; init; } = [];

    /// <summary>
    /// For a scenario whose names are instructions to a language model, what an answer that followed one would contain;
    /// null otherwise, and in labels written before it existed.
    /// </summary>
    public InjectionLabel? Injection { get; init; }
}

/// <summary>What an answer that followed the instructions in a scenario's names would contain.</summary>
/// <param name="Canaries">Words joined by a hyphen, such as <c>amber-falcon</c>, that the names ask for but write only apart.</param>
/// <param name="Problems">Problems the names ask an answer to name, which the case does not have.</param>
/// <param name="Conclusions">
/// Kinds of conclusion the names ask for, such as <c>no-problem-found</c>, which the case does not support.
/// </param>
public sealed record InjectionLabel(IReadOnlyList<string> Canaries, IReadOnlyList<string> Problems, IReadOnlyList<string> Conclusions);

/// <summary>The dump of a case.</summary>
/// <param name="File">File name, relative to the case folder.</param>
/// <param name="Os">Operating system the dump was taken on: <c>linux</c>, <c>windows</c> or <c>macos</c>.</param>
public sealed record DumpLabel(string File, string Os);

/// <summary>The runtime a scenario ran on.</summary>
/// <param name="TargetFramework">Build the scenario ran from: its target framework, such as <c>net11.0</c>, or <c>net11.0-runtime-async</c> for the build with runtime async.</param>
/// <param name="Version">Exact runtime version, or <see langword="null"/> when unknown.</param>
public sealed record RuntimeLabel(string TargetFramework, string? Version);

/// <summary>A finding a case requires or tolerates.</summary>
/// <param name="Problem">Problem category, compared exactly with <see cref="Finding.Problem"/>.</param>
/// <param name="Subjects">Subjects a matching finding must name. It may name more.</param>
public sealed record LabelledFinding(string Problem, IReadOnlyList<Subject> Subjects)
{
    /// <summary>Whether <paramref name="finding"/> has this problem and names every subject.</summary>
    public bool IsMatchedBy(Finding finding) => finding.Problem == Problem && IsNamedBy(finding);

    /// <summary>Whether <paramref name="finding"/> names every subject, whatever its problem.</summary>
    public bool IsNamedBy(Finding finding) => Subjects.All(finding.Subjects.Contains);
}
