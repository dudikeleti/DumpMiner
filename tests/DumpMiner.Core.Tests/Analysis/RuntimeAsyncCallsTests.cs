// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class RuntimeAsyncCallsTests
{
    [Theory]
    [InlineData("FindAsync", "FindAsync")]
    [InlineData("FindAsync[[System.__Canon, System.Private.CoreLib]]", "FindAsync")]
    [InlineData("FindAsync[[System.Int32, System.Private.CoreLib],[System.__Canon, System.Private.CoreLib]]", "FindAsync")]
    [InlineData("<Main>g__Core|4_0", "<Main>g__Core|4_0")]
    [InlineData("[[", "[[")]
    public void A_method_is_named_without_its_instantiation(string method, string expected) =>
        Assert.Equal(expected, RuntimeAsyncCalls.WithoutInstantiation(method));
}
