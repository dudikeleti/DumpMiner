// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Evaluation;

/// <summary>How the analysis compared the objects whose values were missing with the others of their type.</summary>
public sealed record ComparisonEvaluation
{
    /// <summary>The programs that the analysis was built with.</summary>
    public required ComparisonAccuracy Development { get; init; }

    /// <summary>The programs whose results nobody looked at while the analysis was built.</summary>
    public required ComparisonAccuracy HeldOut { get; init; }

    /// <summary>Both, for each scenario, operating system and target framework, ordered by these.</summary>
    public required IReadOnlyList<ComparisonSlice> Slices { get; init; }
}

/// <summary>How the analysis compared the objects of the crashes of one scenario, operating system and target framework.</summary>
public sealed record ComparisonSlice
{
    /// <summary>Scenario name: it says how the programs were compiled.</summary>
    public required string Scenario { get; init; }

    /// <summary>Operating system.</summary>
    public required string Os { get; init; }

    /// <summary>Target framework.</summary>
    public required string TargetFramework { get; init; }

    /// <summary>The programs that the analysis was built with.</summary>
    public required ComparisonAccuracy Development { get; init; }

    /// <summary>The programs whose results nobody looked at while the analysis was built.</summary>
    public required ComparisonAccuracy HeldOut { get; init; }
}

/// <summary>Of a set of crashes, how many the analysis compared right.</summary>
public sealed record ComparisonAccuracy
{
    /// <summary>Crashes that have others to compare with.</summary>
    public required int Crashes { get; init; }

    /// <summary>Crashes that have none, so that comparing anything is wrong.</summary>
    public required int Traps { get; init; }

    /// <summary>Crashes by the verdict on the comparison; for the traps, only a wrong one counts.</summary>
    public required int Right { get; init; }

    /// <summary>Crashes whose numbers are right, but not all that the objects have in common was found, or of every object with the field and not of the type alone.</summary>
    public required int Incomplete { get; init; }

    /// <summary>Crashes, traps included, with a number that is wrong, or something said to be in common that is not labelled.</summary>
    public required int Wrong { get; init; }

    /// <summary>Crashes that the analysis compared with nothing.</summary>
    public required int Silent { get; init; }

    /// <summary>What the objects have in common, of the crashes whose missing value the analysis followed back to its field.</summary>
    public required int Traits { get; init; }

    /// <summary>How many of these the analysis found.</summary>
    public required int TraitsFound { get; init; }

    /// <summary>Share of the crashes compared right.</summary>
    public Ratio RightComparison => new(Right, Crashes);

    /// <summary>Share of the crashes, traps included, compared wrong.</summary>
    public Ratio WrongComparison => new(Wrong, Crashes + Traps);

    /// <summary>Share of what the objects have in common that was found, where the field was known.</summary>
    public Ratio Trait => new(TraitsFound, Traits);
}

/// <summary>How the analysis compared the objects of one labelled crash.</summary>
public sealed record ComparisonResult
{
    /// <summary>Whether there is nothing to compare.</summary>
    public required bool Trap { get; init; }

    /// <summary>The verdict on the comparison.</summary>
    public required ComparisonVerdict Verdict { get; init; }

    /// <summary>What the objects without the value have in common, each as its kind and its field.</summary>
    public required IReadOnlyList<string> Traits { get; init; }

    /// <summary>Of <see cref="Traits"/>, those that the analysis found, with the right numbers.</summary>
    public required IReadOnlyList<string> Found { get; init; }

    /// <summary>What is wrong, as sentences.</summary>
    public required IReadOnlyList<string> Mistakes { get; init; }
}

/// <summary>The verdict on how the analysis compared the objects of a crash.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ComparisonVerdict>))]
public enum ComparisonVerdict
{
    /// <summary>Every number is right, and what the objects have in common is what the label says.</summary>
    Right,

    /// <summary>Every number is right, but something that the objects have in common was not found, or the numbers are of every object with the field.</summary>
    Incomplete,

    /// <summary>A number is wrong, or something is said to be in common that the label does not have.</summary>
    Wrong,

    /// <summary>The analysis compared nothing, which is right for a trap.</summary>
    Silent,
}
