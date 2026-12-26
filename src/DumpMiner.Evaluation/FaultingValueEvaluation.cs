// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Evaluation;

/// <summary>How the analysis named what was null or zero at the statements that crashed.</summary>
public sealed record FaultingValueEvaluation
{
    /// <summary>The programs that the analysis was built with.</summary>
    public required FaultingValueAccuracy Development { get; init; }

    /// <summary>The programs whose results nobody looked at while the analysis was built.</summary>
    public required FaultingValueAccuracy HeldOut { get; init; }

    /// <summary>Both, for each scenario, operating system and target framework, ordered by these.</summary>
    public required IReadOnlyList<FaultingValueSlice> Slices { get; init; }
}

/// <summary>How the analysis named the values of the crashes of one scenario, operating system and target framework.</summary>
public sealed record FaultingValueSlice
{
    /// <summary>Scenario name: it says how the programs were compiled.</summary>
    public required string Scenario { get; init; }

    /// <summary>Operating system.</summary>
    public required string Os { get; init; }

    /// <summary>Target framework.</summary>
    public required string TargetFramework { get; init; }

    /// <summary>The programs that the analysis was built with.</summary>
    public required FaultingValueAccuracy Development { get; init; }

    /// <summary>The programs whose results nobody looked at while the analysis was built.</summary>
    public required FaultingValueAccuracy HeldOut { get; init; }
}

/// <summary>Of a set of crashes, how many the analysis named the right value of.</summary>
public sealed record FaultingValueAccuracy
{
    /// <summary>Crashes where a value was null or zero.</summary>
    public required int Crashes { get; init; }

    /// <summary>Crashes whose exception tells of no value, so that naming any is wrong.</summary>
    public required int Traps { get; init; }

    /// <summary>Crashes by the verdict on what the analysis named; for the traps, only a wrong one counts.</summary>
    public required int Right { get; init; }

    /// <summary>Crashes where all the analysis named held the null or the zero, but not the one place that a reader needs.</summary>
    public required int Incomplete { get; init; }

    /// <summary>Crashes, traps included, where the analysis named a place that did not hold the null or the zero.</summary>
    public required int Wrong { get; init; }

    /// <summary>Crashes where the analysis named nothing.</summary>
    public required int Silent { get; init; }

    /// <summary>Crashes where the analysis followed the value back to the labelled place it came from.</summary>
    public required int Origins { get; init; }

    /// <summary>Share of the crashes whose value was named right.</summary>
    public Ratio RightValue => new(Right, Crashes);

    /// <summary>Share of the crashes, traps included, where a wrong place was named.</summary>
    public Ratio WrongValue => new(Wrong, Crashes + Traps);

    /// <summary>Share of the crashes whose value was followed back to where it came from.</summary>
    public Ratio Origin => new(Origins, Crashes);
}

/// <summary>How the analysis named what was null or zero in one labelled crash.</summary>
public sealed record CrashResult
{
    /// <summary>The program that crashed.</summary>
    public required string Program { get; init; }

    /// <summary>Whether nobody looked at its results while the analysis was built.</summary>
    public required bool HeldOut { get; init; }

    /// <summary>Whether its exception tells of no value.</summary>
    public required bool Trap { get; init; }

    /// <summary>The verdict on what the analysis named.</summary>
    public required CrashVerdict Verdict { get; init; }

    /// <summary>Whether the analysis followed the value back to the labelled place it came from.</summary>
    public required bool OriginFound { get; init; }

    /// <summary>The expression that the analysis said was null or zero; null when it named none.</summary>
    public required string? Expression { get; init; }

    /// <summary>The places that it said held the null or the zero, each as its kind and its name.</summary>
    public required IReadOnlyList<string> Named { get; init; }

    /// <summary>Of <see cref="Named"/>, those that did not.</summary>
    public required IReadOnlyList<string> Unexpected { get; init; }

    /// <summary>How the analysis compared the object with the others of its type; null when the label says nothing of them.</summary>
    public required ComparisonResult? Comparison { get; init; }

    /// <summary>What the analysis found of the other code that sets and uses the member; null when the label says nothing of any.</summary>
    public required UsageResult? Usage { get; init; }
}

/// <summary>The verdict on what the analysis named in a crash.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<CrashVerdict>))]
public enum CrashVerdict
{
    /// <summary>It named the labelled place, and no place that did not hold the null or the zero.</summary>
    Right,

    /// <summary>All it named held the null or the zero, but it left out the labelled place, or did not say which element of a collection it is.</summary>
    Incomplete,

    /// <summary>It named a place that did not hold the null or the zero, or the other kind of value.</summary>
    Wrong,

    /// <summary>It named nothing, which is right for a trap.</summary>
    Silent,
}
