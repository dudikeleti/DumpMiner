// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Mcp;

namespace DumpMiner.Tests.Mcp;

public sealed class PagingTests
{
    [Fact]
    public void A_cursor_continues_where_its_page_ended()
    {
        Page first = Paging.PageOf(total: 45, offset: 0, count: 20, "list_modules\nh-1\n");

        Assert.True(first.Truncated);
        Assert.Equal(20, Paging.OffsetOf(first.NextCursor, "list_modules\nh-1\n"));
    }

    [Fact]
    public void The_last_page_has_no_cursor()
    {
        Page last = Paging.PageOf(total: 45, offset: 40, count: 5, "q");

        Assert.False(last.Truncated);
        Assert.Null(last.NextCursor);
        Assert.Equal(45, last.Total);
    }

    [Theory]
    [InlineData("list_modules\nh-2\n")]
    [InlineData("list_modules\nh-1\nsystem")]
    public void A_cursor_of_another_query_is_rejected(string otherQuery)
    {
        string cursor = Paging.PageOf(total: 45, offset: 0, count: 20, "list_modules\nh-1\n").NextCursor!;

        Assert.Throws<ArgumentException>(() => Paging.OffsetOf(cursor, otherQuery));
    }

    [Theory]
    [InlineData("not a cursor!")]
    [InlineData("MjA")]
    public void A_cursor_this_server_did_not_write_is_rejected(string cursor) =>
        Assert.Throws<ArgumentException>(() => Paging.OffsetOf(cursor, "q"));
}
