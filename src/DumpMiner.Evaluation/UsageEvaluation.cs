// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Evaluation;

/// <summary>What the analysis found of the code that sets and uses the members whose values were missing.</summary>
public sealed record UsageEvaluation
{
    /// <summary>The programs that the analysis was built with.</summary>
    public required UsageAccuracy Development { get; init; }

    /// <summary>The programs whose results nobody looked at while the analysis was built.</summary>
    public required UsageAccuracy HeldOut { get; init; }

    /// <summary>Both, for each scenario, operating system and target framework, ordered by these.</summary>
    public required IReadOnlyList<UsageSlice> Slices { get; init; }
}

/// <summary>What the analysis found of the code of the crashes of one scenario, operating system and target framework.</summary>
public sealed record UsageSlice
{
    /// <summary>Scenario name: it says how the programs were compiled.</summary>
    public required string Scenario { get; init; }

    /// <summary>Operating system.</summary>
    public required string Os { get; init; }

    /// <summary>Target framework.</summary>
    public required string TargetFramework { get; init; }

    /// <summary>The programs that the analysis was built with.</summary>
    public required UsageAccuracy Development { get; init; }

    /// <summary>The programs whose results nobody looked at while the analysis was built.</summary>
    public required UsageAccuracy HeldOut { get; init; }
}

/// <summary>Of the code of a set of crashes, how much the analysis found.</summary>
public sealed record UsageAccuracy
{
    /// <summary>Crashes whose other code is labelled.</summary>
    public required int Crashes { get; init; }

    /// <summary>Crashes that the analysis said nothing of the other code of.</summary>
    public required int Silent { get; init; }

    /// <summary>Methods that fail without the value as the one that crashed did.</summary>
    public required int Unchecked { get; init; }

    /// <summary>How many of these the analysis found.</summary>
    public required int UncheckedFound { get; init; }

    /// <summary>Methods that the analysis said use the value without a check.</summary>
    public required int Reported { get; init; }

    /// <summary>How many of these do not fail without the value.</summary>
    public required int Wrong { get; init; }

    /// <summary>Methods that set the field.</summary>
    public required int Setters { get; init; }

    /// <summary>How many of these the analysis found.</summary>
    public required int SettersFound { get; init; }

    /// <summary>Methods that leave the field without a value: they set it to nothing, or make an object without it.</summary>
    public required int Writers { get; init; }

    /// <summary>How many of these the analysis found.</summary>
    public required int WritersFound { get; init; }

    /// <summary>Methods that make an object which has a value there when they are done with it.</summary>
    public required int Makers { get; init; }

    /// <summary>How many of these the analysis said leave it without one on every way.</summary>
    public required int MakersWrong { get; init; }

    /// <summary>Share of the methods that fail without the value that were found.</summary>
    public Ratio Use => new(UncheckedFound, Unchecked);

    /// <summary>Share of the methods said to use the value without a check that do not fail without it.</summary>
    public Ratio WrongUse => new(Wrong, Reported);

    /// <summary>Share of the methods that set the field that were found.</summary>
    public Ratio Setter => new(SettersFound, Setters);

    /// <summary>Share of the methods that leave the field without a value that were found.</summary>
    public Ratio Writer => new(WritersFound, Writers);

    /// <summary>Share of the methods that make an object with a value that were said to leave it without one.</summary>
    public Ratio WrongWriter => new(MakersWrong, Makers);
}

/// <summary>What the analysis found of the code of one labelled crash. Methods are <c>Namespace.Type.Method</c>, without type arguments.</summary>
public sealed record UsageResult
{
    /// <summary>Whether the analysis said nothing.</summary>
    public required bool Silent { get; init; }

    /// <summary>The methods that fail without the value as the one that crashed did, which is not one of them.</summary>
    public required IReadOnlyList<string> Unchecked { get; init; }

    /// <summary>The methods that the analysis said use the value without a check, but for the one that crashed.</summary>
    public required IReadOnlyList<string> Reported { get; init; }

    /// <summary>Of <see cref="Reported"/>, those that do not fail without the value.</summary>
    public required IReadOnlyList<string> Wrong { get; init; }

    /// <summary>The methods that set the field.</summary>
    public required IReadOnlyList<string> Setters { get; init; }

    /// <summary>Of <see cref="Setters"/>, those that the analysis did not find.</summary>
    public required IReadOnlyList<string> SettersMissed { get; init; }

    /// <summary>The methods that leave the field without a value.</summary>
    public required IReadOnlyList<string> Writers { get; init; }

    /// <summary>Of <see cref="Writers"/>, those that the analysis did not find.</summary>
    public required IReadOnlyList<string> WritersMissed { get; init; }

    /// <summary>The methods that make an object which has a value there when they are done with it.</summary>
    public required IReadOnlyList<string> Makers { get; init; }

    /// <summary>Of <see cref="Makers"/>, those that the analysis said leave it without one on every way.</summary>
    public required IReadOnlyList<string> MakersWrong { get; init; }
}
