// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ListPageTests
{
    private static readonly int[] Items = [1, 2, 3, 4, 5];

    [Theory]
    [InlineData(0, 0, new[] { 1, 2, 3, 4, 5 }, 0, false)]
    [InlineData(0, 2, new[] { 1, 2 }, 0, true)]
    [InlineData(2, 2, new[] { 3, 4 }, 2, true)]
    [InlineData(3, 2, new[] { 4, 5 }, 3, false)]
    [InlineData(4, 0, new[] { 5 }, 4, false)]
    [InlineData(5, 2, new int[0], 5, false)]
    [InlineData(9, 0, new int[0], 5, false)]
    public void A_page_says_where_it_starts_and_whether_items_follow_it(int skip, int top, int[] expected, int start, bool truncated)
    {
        (List<int> page, ListPage where) = ListPage.Take(Items, skip, top);

        Assert.Equal(expected, page);
        Assert.Equal((Items.Length, start, expected.Length, truncated), (where.Total, where.Skip, where.Count, where.Truncated));
        Assert.Equal(where, ListPage.Of(Items.Length, skip, top));
    }

    [Fact]
    public void Pages_join_up_into_the_whole_list()
    {
        List<int> joined = [];
        for (int skip = 0; ; skip += 2)
        {
            (List<int> page, ListPage where) = ListPage.Take(Items, skip, 2);
            joined.AddRange(page);
            if (!where.Truncated)
            {
                break;
            }
        }

        Assert.Equal(Items, joined);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    public void A_negative_skip_or_top_is_rejected(int skip, int top) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ListPage.Take(Items, skip, top));
}
