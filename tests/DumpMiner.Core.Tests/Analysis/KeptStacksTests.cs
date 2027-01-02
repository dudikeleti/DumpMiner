// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public class KeptStacksTests
{
    private static readonly HashSet<string> s_coreLibrary = ["System.Number", "System.Decimal", "System.Collections.Generic.Dictionary`2"];

    [Theory]
    [InlineData("at Shop.Rates.Parse(String text) in C:\\shop\\Rates.cs:line 12", "Shop.Rates.Parse")]
    [InlineData("at Shop.Rates..cctor()", "Shop.Rates..cctor")]
    [InlineData("at Shop.Json.Read[TKey,TValue](Stream from)", "Shop.Json.Read")]
    [InlineData("at Shop.Orders.<>c__DisplayClass4_0.<Load>b__1(Order order)", "Shop.Orders.<>c__DisplayClass4_0.<Load>b__1")]
    [InlineData("bei Shop.Rates.Parse(String text)", "Shop.Rates.Parse")]
    [InlineData("à Shop.Rates.Parse(String text) dans C:\\shop\\Rates.cs:ligne 12", "Shop.Rates.Parse")]
    [InlineData("場所 Shop.Rates.Parse(String text)", "Shop.Rates.Parse")]
    [InlineData("위치: Shop.Rates.Parse(String text)", "Shop.Rates.Parse")]
    [InlineData("--- End of stack trace from previous location ---", null)]
    [InlineData("The rates of (today) are missing", null)]
    [InlineData("Shop.Rates.Parse(String text)", null)]
    public void A_line_names_its_method_in_every_language(string line, string? expected) => Assert.Equal(expected, KeptStacks.MethodOf(line));

    [Fact]
    public void The_method_that_threw_is_the_first_outside_the_core_library()
    {
        KeptStackText? stack = KeptStacks.Parse(
            """
               at System.Number.ThrowFormatException[TChar](ReadOnlySpan`1 value)
               at System.Decimal.Parse(String s)
               at Shop.Rates.Parse(String text)
               at Shop.Rates..cctor()
            --- End of stack trace from previous location ---

            """,
            cut: false,
            s_coreLibrary.Contains);

        Assert.NotNull(stack);
        Assert.Equal(("Shop.Rates.Parse", 5, false), (stack.ThrownIn, stack.LineCount, stack.LineCountIsLowerBound));
        Assert.Equal(["at System.Number.ThrowFormatException[TChar](ReadOnlySpan`1 value)", "at System.Decimal.Parse(String s)"], stack.Lines.Take(2));
    }

    [Fact]
    public void The_innermost_method_threw_when_all_are_in_the_core_library() =>
        Assert.Equal("System.Collections.Generic.Dictionary`2.Entry.Find", KeptStacks.Parse("at System.Collections.Generic.Dictionary`2.Entry.Find()\r\nat System.Decimal.Parse(String s)", cut: false, s_coreLibrary.Contains)?.ThrownIn);

    [Fact]
    public void A_long_text_is_cut_and_says_so()
    {
        KeptStackText? stack = KeptStacks.Parse(string.Join('\n', Enumerable.Range(0, 1000).Select(static i => $"at Shop.Tree.Walk{i}()")), cut: true, s_coreLibrary.Contains);

        Assert.Equal((256, 1000, true, "Shop.Tree.Walk0"), (stack?.Lines.Count, stack?.LineCount, stack?.LineCountIsLowerBound, stack?.ThrownIn));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r\n  \n")]
    public void A_text_without_a_line_is_no_stack(string text) => Assert.Null(KeptStacks.Parse(text, cut: false, s_coreLibrary.Contains));
}
