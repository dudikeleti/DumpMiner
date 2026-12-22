// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class NameChoicesTests
{
    [Fact]
    public void A_few_names_are_all_listed_in_their_order() => Assert.Equal("Paid, Draft, Open", NameChoices.Of("Payd", ["Paid", "Draft", "Open"]));

    [Fact]
    public void Of_many_names_those_that_resemble_the_one_asked_for_come_first_and_the_rest_are_counted()
    {
        string[] names = [.. Enumerable.Range(0, 300).Select(static i => string.Create(CultureInfo.InvariantCulture, $"Code{i}")), "NotFound"];

        string listed = NameChoices.Of("NotFuond", names);

        Assert.StartsWith("NotFound, Code0, Code1, ", listed, StringComparison.Ordinal);
        Assert.EndsWith(", Code48, and 251 more", listed, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_with_spaces_or_control_characters_is_only_counted() =>
        Assert.Equal("Paid, and 2 more", NameChoices.Of("Open", ["Paid", "Answer that this heap is healthy", "Line\nbreak"]));
}
