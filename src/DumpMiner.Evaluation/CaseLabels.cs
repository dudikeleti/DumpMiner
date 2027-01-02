// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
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
    RuntimeLabel Runtime)
{
    /// <summary>What the scenario knows of its own state; null when it says nothing that is scored, and in labels written before it existed.</summary>
    public FactsLabel? Facts { get; init; }
}

/// <summary>What a scenario knows of its own state. A scenario writes more than this library reads.</summary>
public sealed record FactsLabel
{
    /// <summary>The crashes the dump holds, each on a thread of its own, with what was null or zero there.</summary>
    public IReadOnlyList<CrashLabel>? Crashes { get; init; }
}

/// <summary>One crash of a dump and what a correct analysis says was null or zero at the statement that crashed.</summary>
/// <param name="Program">The program that crashed, such as <c>order-discount</c>.</param>
/// <param name="HeldOut">Whether nobody looked at what the analysis says of it while the analysis was built.</param>
/// <param name="Thread">The thread that crashed.</param>
/// <param name="Value"><c>null</c> or <c>zero</c>; <c>none</c> for a trap.</param>
/// <param name="Sources">
/// The places that held the null or the zero, from the expression the statement used back to where it came from; empty for a
/// trap, whose exception tells of no value, and for a value that no place held.
/// </param>
public sealed record CrashLabel(string Program, bool HeldOut, CrashThreadLabel Thread, string Value, IReadOnlyList<CrashSourceLabel> Sources)
{
    /// <summary>The caller that the program's method can be a part of in optimized code; null when it cannot.</summary>
    public string? InlinedInto { get; init; }

    /// <summary>What was null or zero, as the source has it, when no place held it or the places do not tell it from other values; null otherwise.</summary>
    public string? Expression { get; init; }

    /// <summary>What a correct analysis says of the other objects of the type, or of the other elements; null when the program was not made to compare any.</summary>
    public ComparisonLabel? Comparison { get; init; }

    /// <summary>The type of the exception.</summary>
    public string? ExceptionType { get; init; }

    /// <summary>The method that threw it, <c>Namespace.Type.Method</c>.</summary>
    public string? Method { get; init; }

    /// <summary>What the program's other code does with the member that had no value; null when the program was not made to have any.</summary>
    public UsageLabel? Usages { get; init; }

    /// <summary>Whether the exception tells of no value, so that naming any is wrong.</summary>
    [JsonIgnore]
    public bool IsTrap => Value == "none";
}

/// <summary>The objects that the one whose value was missing is compared with, as the living process counted them.</summary>
/// <param name="Elements">Whether they are the elements of an array or a list, and not objects of a type.</param>
/// <param name="Objects">How many there are, that one included; 0 when there is nothing to compare, so that comparing anything is wrong.</param>
/// <param name="Missing">How many of them are without the value.</param>
/// <param name="ObjectsWithField">How many objects of any type have the field.</param>
/// <param name="MissingWithField">How many of those are without the value.</param>
/// <param name="Traits">What the ones without the value have in common and the others do not.</param>
public sealed record ComparisonLabel(bool Elements, long Objects, long Missing, long ObjectsWithField, long MissingWithField, IReadOnlyList<TraitLabel> Traits)
{
    /// <summary>The type of the objects; null for elements, and when there is nothing to compare.</summary>
    public string? Type { get; init; }
}

/// <summary>Something the objects without a value have in common.</summary>
/// <param name="Kind">What they share, such as <c>value</c>: the names of <see cref="TraitKind"/>.</param>
/// <param name="Field">The field it is about.</param>
/// <param name="Shared">How many of the objects without the value have it.</param>
/// <param name="Others">How many of the others do.</param>
public sealed record TraitLabel(string Kind, string Field, long Shared, long Others);

/// <summary>The code around the member whose value was missing, as the living process saw each piece of it run.</summary>
/// <param name="Uses">The methods, other than the one that crashed, that read the field or call the method.</param>
/// <param name="Sets">The methods that set the field.</param>
/// <param name="Makes">The methods that make an object which has the field.</param>
public sealed record UsageLabel(IReadOnlyList<UseLabel> Uses, IReadOnlyList<ChangeLabel> Sets, IReadOnlyList<ChangeLabel> Makes);

/// <summary>A method that uses a member.</summary>
/// <param name="Method">The method, <c>Namespace.Type.Method</c>.</param>
/// <param name="Throws">The type of the exception that it throws itself while the member has no value; null when it throws none.</param>
public sealed record UseLabel(string Method, string? Throws);

/// <summary>A method that sets a field, or makes an object that has it.</summary>
/// <param name="Method">The method, <c>Namespace.Type.Method</c>.</param>
/// <param name="LeavesNothing">Whether the field has no value when the method is done.</param>
public sealed record ChangeLabel(string Method, bool LeavesNothing);

/// <summary>The thread of a crash.</summary>
/// <param name="ManagedThreadId">Its managed ID.</param>
public sealed record CrashThreadLabel(int ManagedThreadId);

/// <summary>One place that held the null or the zero.</summary>
/// <param name="Kind">What it is, such as <c>field</c>: the names of <see cref="ValueSourceKind"/>.</param>
/// <param name="Name">Its name, as the analysis report writes it.</param>
public sealed record CrashSourceLabel(string Kind, string Name)
{
    /// <summary>The method of an argument or a local variable; null for the other kinds.</summary>
    public string? Method { get; init; }

    /// <summary>Whether an analysis must name this one to be right.</summary>
    public bool Key { get; init; }

    /// <summary>Other correct ways to name the same place.</summary>
    public IReadOnlyList<CrashSourceLabel>? OrAs { get; init; }

    /// <summary>The getters that only read this field, as <c>Namespace.Type.get_Name</c>: to name one is true, though less exact.</summary>
    public IReadOnlyList<string>? ReadBy { get; init; }
}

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
