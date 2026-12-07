// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ThreadTracesTests
{
    [Theory]
    [InlineData("4bf92f3577b34da6a3ce929d0e0e4736", 32, true)]
    [InlineData("00f067aa0ba902b7", 16, true)]
    [InlineData("00000000000000000000000000000001", 32, true)]
    [InlineData("00000000000000000000000000000000", 32, false)]
    [InlineData("4BF92F3577B34DA6A3CE929D0E0E4736", 32, false)]
    [InlineData("4bf92f3577b34da6a3ce929d0e0e473", 32, false)]
    [InlineData("4bf92f3577b34da6a3ce929d0e0e47366", 32, false)]
    [InlineData("4bf92f3577b34da6a3ce929d0e0e473g", 32, false)]
    [InlineData("|4bf92f3577b34da6a3ce929d0e0e47.", 32, false)]
    public void Only_lowercase_hex_of_the_length_that_is_not_all_zero_is_a_W3C_ID(string text, int length, bool expected) =>
        Assert.Equal(expected, ThreadTraces.IsW3CId(text, length));

    [Fact]
    public void A_trace_subject_takes_only_a_W3C_trace_ID()
    {
        Assert.Equal("4bf92f3577b34da6a3ce929d0e0e4736", Subject.Trace("4bf92f3577b34da6a3ce929d0e0e4736").Id);
        Assert.Throws<ArgumentException>("traceId", () => Subject.Trace("4BF92F3577B34DA6A3CE929D0E0E4736"));
        Assert.Throws<ArgumentException>("traceId", () => Subject.Trace("00f067aa0ba902b7"));
        Assert.Throws<ArgumentNullException>("traceId", () => Subject.Trace(null!));
    }
}
