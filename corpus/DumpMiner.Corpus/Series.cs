// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios;

namespace DumpMiner.Corpus;

/// <summary>
/// A synthetic program observed over time: it runs in steps, and the generator dumps the same process after each one,
/// so a diff of the dumps can be checked against what the program is known to have kept.
/// </summary>
internal abstract class Series
{
    /// <summary>Stable identifier, used in folder names and labels; unique among scenarios and series.</summary>
    public abstract string Name { get; }

    /// <summary>One-line title.</summary>
    public abstract string Title { get; }

    /// <summary>What the program does between dumps and what a diff of them should conclude.</summary>
    public abstract string Description { get; }

    /// <summary>Problem category: <c>none</c> for traps, otherwise <c>memory-leak</c> or <c>memory-growth</c>.</summary>
    public abstract string Problem { get; }

    /// <summary>Number of steps, each followed by a dump; at least three, so growth can be told from warm-up.</summary>
    public virtual int Steps => 3;

    /// <summary>Whether the series ends with <see cref="Fix"/> and a dump of the same process after it.</summary>
    public virtual bool HasFix => false;

    /// <summary>
    /// Runs step <paramref name="step"/> (from 1) in this process and returns facts that are only known at run time,
    /// such as how many objects the program now keeps.
    /// </summary>
    public abstract JsonObject Step(int step);

    /// <summary>Applies the fix of the defect to the state the steps built, as a corrected program would have.</summary>
    public virtual JsonObject Fix() => throw new NotSupportedException($"{Name} has no fix.");

    /// <summary>
    /// What a correct diff of the step dumps reports as growing, from the facts of the last step: the types that grew
    /// and the field that holds them. Empty for traps, where nothing grows.
    /// </summary>
    public abstract IReadOnlyList<ExpectedFinding> Grown(JsonObject facts);

    /// <summary>The fact that names <paramref name="key"/> in <paramref name="facts"/>, as a string.</summary>
    protected static string Fact(JsonObject facts, string key) => facts[key]!.GetValue<string>();
}

/// <summary>Every series in the corpus.</summary>
internal static class SeriesCatalog
{
    public static IReadOnlyList<Series> All { get; } =
    [
        new EventSubscriberGrowthSeries(),
        new StaticCollectionGrowthSeries(),
        new SingletonCacheGrowthSeries(),
        new BoundedCacheWarmupSeries(),
        new SteadyStateSeries(),
        new FinalizerOrderSeries(),
        new AllocationChurnSeries(),
    ];

    /// <summary>
    /// The series this build runs: the builds for Windows host only the scenarios that need a UI framework, and those with
    /// runtime async only the scenarios with async methods.
    /// </summary>
    public static IEnumerable<Series> Hosted =>
#if WINDOWS || RUNTIME_ASYNC
        [];
#else
        All;
#endif

    public static Series? Find(string name) => All.FirstOrDefault(s => s.Name == name);

    public static void WriteList(TextWriter writer)
    {
        foreach (var series in All)
        {
            writer.WriteLine($"{series.Name,-24} {series.Title} ({series.Steps} steps{(series.HasFix ? " and a fix" : string.Empty)})");
        }
    }

    public static void WriteHosted(TextWriter writer)
    {
        foreach (var series in Hosted)
        {
            writer.WriteLine(series.Name);
        }
    }
}
