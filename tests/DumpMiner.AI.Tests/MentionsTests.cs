// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.AI;

namespace DumpMiner.Tests.AI;

public sealed class MentionsTests
{
    [Theory]
    [InlineData("See O3.evidence.E1.root.")]
    [InlineData("As E1.frames shows.")]
    [InlineData("As O2.threads.4.frames shows.")]
    [InlineData("This is common in ASP.NET, e.g. here.")]
    public void A_path_into_a_result_and_prose_name_no_code(string text) => Assert.Empty(Mentions.Names(text));

    [Theory]
    [InlineData("It runs O3.Shop.Ledger.Transfer.", "Shop.Ledger.Transfer", 11)]
    [InlineData("It waits in O3.threads.Monitor.Enter.", "Monitor.Enter", 23)]
    [InlineData("It waits in Monitor.Enter.", "Monitor.Enter", 12)]
    public void A_name_after_a_path_into_a_result_is_a_code_name(string text, string name, int start)
    {
        Assert.Equal([name], Mentions.Names(text));
        Assert.Equal([(name, start)], Mentions.NameSpans(text));
    }
}
