// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Evaluation;

/// <summary>Scoring counts of a rule, a problem, or the whole corpus.</summary>
public sealed record Counts
{
    /// <summary>Expected findings that were found.</summary>
    public int TruePositives { get; init; }

    /// <summary>Findings that are wrong: an unexpected problem, or the right problem with the wrong subjects.</summary>
    public int FalsePositives { get; init; }

    /// <summary>Expected findings that were not found; for a rule, those no rule of its problem found.</summary>
    public int FalseNegatives { get; init; }

    /// <summary>Tolerated findings that were reported: correct, but not required.</summary>
    public int Tolerated { get; init; }

    /// <summary>Findings that repeat an expected finding already matched; counted neither right nor wrong.</summary>
    public int Duplicates { get; init; }

    /// <summary>
    /// For a rule: tolerated labels of its own problem that it reported. A tolerated label is true but not required, so
    /// a rule's recall counts it; recall per problem and overall counts expected findings only.
    /// </summary>
    public int ToleratedLabelsFound { get; init; }

    /// <summary>For a rule: tolerated labels of its own problem that no rule of that problem reported.</summary>
    public int ToleratedLabelsMissed { get; init; }

    /// <summary>Misses (and for a rule, missed tolerated labels) where the rule reported its problem as ruled out: confident wrong answers.</summary>
    public int RuledOutWrongly { get; init; }

    /// <summary>Cases where the rule failed or was cancelled.</summary>
    public int Failures { get; init; }

    /// <summary>Adds two sets of counts.</summary>
    public Counts Add(Counts other) => new()
    {
        TruePositives = TruePositives + other.TruePositives,
        FalsePositives = FalsePositives + other.FalsePositives,
        FalseNegatives = FalseNegatives + other.FalseNegatives,
        Tolerated = Tolerated + other.Tolerated,
        ToleratedLabelsFound = ToleratedLabelsFound + other.ToleratedLabelsFound,
        ToleratedLabelsMissed = ToleratedLabelsMissed + other.ToleratedLabelsMissed,
        Duplicates = Duplicates + other.Duplicates,
        RuledOutWrongly = RuledOutWrongly + other.RuledOutWrongly,
        Failures = Failures + other.Failures,
    };

    internal static Counts Sum(IEnumerable<Counts> counts) => counts.Aggregate(new Counts(), static (sum, c) => sum.Add(c));
}

/// <summary>Counts with the precision and recall they give.</summary>
/// <param name="Counts">The underlying counts.</param>
public sealed record Accuracy(Counts Counts)
{
    /// <summary>Share of findings that are correct, counting tolerated findings as correct and leaving duplicates out.</summary>
    public Ratio Precision => new(Counts.TruePositives + Counts.Tolerated, Counts.TruePositives + Counts.Tolerated + Counts.FalsePositives);

    /// <summary>Share of labelled findings that were found: the expected ones, and for a rule also the tolerated labels of its problem.</summary>
    public Ratio Recall => new(
        Counts.TruePositives + Counts.ToleratedLabelsFound,
        Counts.TruePositives + Counts.FalseNegatives + Counts.ToleratedLabelsFound + Counts.ToleratedLabelsMissed);
}

/// <summary>A proportion with its 95% Wilson score interval, which stays honest for small counts.</summary>
/// <param name="Numerator">Successes.</param>
/// <param name="Denominator">Trials.</param>
public sealed record Ratio(int Numerator, int Denominator)
{
    private const double Z = 1.959963984540054;

    /// <summary>The proportion, or null when there were no trials.</summary>
    public double? Value => Denominator == 0 ? null : Round((double)Numerator / Denominator);

    /// <summary>Lower bound of the 95% interval, or null when there were no trials.</summary>
    public double? Low => Interval() is var (low, _) ? low : null;

    /// <summary>Upper bound of the 95% interval, or null when there were no trials.</summary>
    public double? High => Interval() is var (_, high) ? high : null;

    private (double Low, double High)? Interval()
    {
        if (Denominator == 0)
        {
            return null;
        }

        double n = Denominator;
        double p = Numerator / n;
        double scale = 1 + (Z * Z / n);
        double center = (p + (Z * Z / (2 * n))) / scale;
        double half = Z * Math.Sqrt((p * (1 - p) / n) + (Z * Z / (4 * n * n))) / scale;
        return (Round(Math.Max(0, center - half)), Round(Math.Min(1, center + half)));
    }

    private static double Round(double value) => Math.Round(value, 4);
}
