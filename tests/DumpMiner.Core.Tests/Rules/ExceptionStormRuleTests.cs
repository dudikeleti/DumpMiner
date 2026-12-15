// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Rules;

namespace DumpMiner.Tests.Rules;

public sealed class ExceptionStormRuleTests
{
    // The first two: the storms of the exception-storm corpus case on .NET 11, with what its generation 0 holds.
    [Theory]
    [InlineData(20_000, 16_153_440L, Confidence.Medium)]
    [InlineData(1_200, 16_153_440L, Confidence.Medium)]
    [InlineData(1_000, 64L * 1024 * 1_000, Confidence.Medium)]
    [InlineData(1_000, (64L * 1024 * 1_000) + 1_000, Confidence.Low)]
    [InlineData(1_000, 256L * 1024 * 1024, Confidence.Low)]
    public void Exceptions_rarer_than_one_per_64_KiB_allocated_lower_the_confidence(int dropped, long allocatedBytes, Confidence confidence) =>
        Assert.Equal(confidence, ExceptionStormRule.ConfidenceOf(dropped, allocatedBytes));

    [Theory]
    [InlineData(1, "At most 1 System.IO.IOException object was thrown in Shop.Files.Read and dropped")]
    [InlineData(25, "At most 25 System.IO.IOException objects were thrown in Shop.Files.Read and dropped")]
    public void The_largest_group_too_small_for_a_finding_is_named_in_number(int dropped, string expected) =>
        Assert.StartsWith(expected, ExceptionStormRule.Largest(dropped, "System.IO.IOException", "Shop.Files.Read"), StringComparison.Ordinal);
}
