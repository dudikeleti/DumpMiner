// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// Where a page of a list is in the whole list: the <c>total</c>, <c>skip</c> and <c>truncated</c> that every list a
/// report shortens carries next to its <c>items</c>.
/// </summary>
/// <param name="Total">Number of items in the whole list.</param>
/// <param name="Skip">Number of items before the first one listed; at most <see cref="Total"/>.</param>
/// <param name="Count">Number of items listed.</param>
internal readonly record struct ListPage(int Total, int Skip, int Count)
{
    /// <summary>Whether items follow those listed.</summary>
    internal bool Truncated => Skip + Count < Total;

    /// <summary>
    /// The items of <paramref name="all"/> after the first <paramref name="skip"/>, at most <paramref name="top"/> of them,
    /// or all that follow when <paramref name="top"/> is 0, and where they are in it.
    /// </summary>
    internal static (List<T> Items, ListPage Page) Take<T>(IReadOnlyList<T> all, int skip, int top)
    {
        ArgumentNullException.ThrowIfNull(all);
        ListPage page = Of(all.Count, skip, top);
        List<T> items = new(page.Count);
        for (int i = page.Skip; i < page.Skip + page.Count; i++)
        {
            items.Add(all[i]);
        }

        return (items, page);
    }

    /// <summary>
    /// Where the items after the first <paramref name="skip"/> of a list of <paramref name="total"/>, at most
    /// <paramref name="top"/> of them or all that follow when it is 0, are in the list.
    /// </summary>
    internal static ListPage Of(int total, int skip, int top)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegative(top);
        int first = Math.Min(skip, total);
        return new ListPage(total, first, top == 0 ? total - first : Math.Min(top, total - first));
    }
}
