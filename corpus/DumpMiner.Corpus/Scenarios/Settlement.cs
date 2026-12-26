// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Settlement;

/// <summary>The bookings of one day, which every booking and the close of the day lock.</summary>
internal sealed class DayBook(DateOnly day)
{
    public DateOnly Day { get; } = day;

    public decimal Total { get; set; }

    public bool Closed { get; set; }
}

internal static class DayClose
{
    /// <summary>
    /// Closes the day once <paramref name="work"/> is done, and keeps the book locked meanwhile: harmless when the work
    /// needs nothing of the book, a deadlock when it books something in it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Close(DayBook book, Func<Task[]> work, ManualResetEventSlim locked)
    {
        lock (book)
        {
            Task[] open = work();
            locked.Set();
            Task.WaitAll(open);
            book.Closed = true;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Book(DayBook book, decimal amount)
    {
        lock (book)
        {
            book.Total += amount;
        }
    }
}
