// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class CirclesTests
{
    [Theory]
    [InlineData("a>b b>c", "")]
    [InlineData("a>b a>c b>d c>d", "")]
    [InlineData("a>a", "a")]
    [InlineData("a>b b>a", "ab")]
    [InlineData("a>b b>c c>a c>d", "abc")]
    [InlineData("d>a a>b b>a b>c", "ab")]
    [InlineData("a>b b>a b>c c>d d>c", "ab cd")]
    [InlineData("c>d d>c a>b b>a b>c", "ab cd")]
    [InlineData("a>b b>c c>b c>a", "abc")]
    [InlineData("a>b b>c c>d d>b a>e e>a", "ae bcd")]
    [InlineData("a>a a>b b>b", "a b")]
    public void Nodes_that_lead_to_each_other_are_one_circle_and_the_circle_that_leads_to_another_comes_first(string edges, string expected)
    {
        ILookup<ulong, ulong> next = edges.Split(' ').ToLookup(static e => (ulong)e[0], static e => (ulong)e[2]);

        List<List<ulong>> circles = Circles.Find(next.Select(static n => n.Key), node => [.. next[node]], TestContext.Current.CancellationToken);

        Assert.Equal(expected, string.Join(' ', circles.Select(static c => string.Concat(c.Order().Select(static n => (char)n)))));
    }

    [Fact]
    public void A_circle_of_a_million_nodes_is_found_and_each_node_is_asked_once()
    {
        const int Nodes = 1_000_000;
        int asked = 0;

        List<List<ulong>> circles = Circles.Find(
            [0],
            node =>
            {
                asked++;
                return [(node + 1) % Nodes];
            },
            TestContext.Current.CancellationToken);

        Assert.Equal((Nodes, Nodes), (Assert.Single(circles).Count, asked));
    }

    [Fact]
    public void A_search_stops_when_it_is_cancelled()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() => Circles.Find([0], static node => [node + 1], cancelled.Token));
    }
}
