// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>Where the items a report lists are in the whole list, so that a page describes itself.</summary>
/// <param name="Total">Number of items in the whole list.</param>
/// <param name="Skip">Number of items before the first one listed; at most <see cref="Total"/>.</param>
/// <param name="Truncated">
/// Whether items follow those listed: <see cref="Skip"/> and the number listed add up to less than <see cref="Total"/>.
/// </param>
public sealed record ListPage(int Total, int Skip, bool Truncated)
{
    /// <summary>
    /// The items of <paramref name="all"/> after the first <paramref name="skip"/>, at most <paramref name="top"/> of them,
    /// or all that follow when <paramref name="top"/> is 0; <paramref name="page"/> says where they are.
    /// </summary>
    internal static List<T> Take<T>(IReadOnlyList<T> all, int skip, int top, out ListPage page)
    {
        ArgumentNullException.ThrowIfNull(all);
        page = Of(all.Count, skip, top);
        return [.. all.Skip(page.Skip).Take(top == 0 ? all.Count : top)];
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
        int count = top == 0 ? total - first : Math.Min(top, total - first);
        return new ListPage(total, first, first + count < total);
    }
}
