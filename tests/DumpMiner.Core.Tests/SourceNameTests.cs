// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Code;

namespace DumpMiner.Tests;

/// <summary>The method that code is written in, and the lambda or the local function of it, from the names that the compiler gives.</summary>
public sealed class SourceNameTests
{
    [Theory]
    [InlineData("Shop.Orders", "Load", "Shop.Orders.Load", null)]
    [InlineData("Shop.Orders+<Load>d__4", "MoveNext", "Shop.Orders.Load", null)]
    [InlineData("Program+<>c", "<<Main>$>b__0_1", "Program.Main", "b__0_1")]
    [InlineData("Program+<>c+<<<Main>$>b__0_1>d", "MoveNext", "Program.Main", "b__0_1")]
    [InlineData("Shop.Orders+<>c__DisplayClass3_0", "<Load>b__2", "Shop.Orders.Load", "b__2")]
    [InlineData("Shop.Orders", "<Load>g__Next|3_0", "Shop.Orders.Load", "g__Next|3_0")]
    [InlineData("Shop.Orders+<<Load>g__Next|3_0>d", "MoveNext", "Shop.Orders.Load", "g__Next|3_0")]
    public void Code_is_named_by_the_method_and_the_lambda_it_is_written_in(string type, string method, string source, string? lambda) =>
        Assert.Equal((source, lambda), (SourceName.Of(type, method), SourceName.Lambda(type, method)));
}
