// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Evaluation;

namespace DumpMiner.Tests.Evaluation;

public sealed class AccuracyTests
{
    [Fact]
    public void Precision_counts_tolerated_findings_as_correct_and_recall_ignores_them()
    {
        var accuracy = new Accuracy(new Counts { TruePositives = 1, Tolerated = 1, FalsePositives = 2, FalseNegatives = 3, Duplicates = 5 });

        Assert.Equal(new Ratio(2, 4), accuracy.Precision);
        Assert.Equal(new Ratio(1, 4), accuracy.Recall);
    }

    [Theory]
    [InlineData(4, 4, 1.0, 0.5101, 1.0)]
    [InlineData(0, 4, 0.0, 0.0, 0.4899)]
    [InlineData(1, 2, 0.5, 0.0945, 0.9055)]
    [InlineData(95, 100, 0.95, 0.8882, 0.9785)]
    public void Wilson_interval_matches_reference_values(int numerator, int denominator, double value, double low, double high)
    {
        var ratio = new Ratio(numerator, denominator);

        Assert.Equal(value, ratio.Value);
        Assert.Equal(low, ratio.Low);
        Assert.Equal(high, ratio.High);
    }

    [Fact]
    public void Ratio_without_trials_has_no_value()
    {
        var ratio = new Ratio(0, 0);

        Assert.Null(ratio.Value);
        Assert.Null(ratio.Low);
        Assert.Null(ratio.High);
    }
}
