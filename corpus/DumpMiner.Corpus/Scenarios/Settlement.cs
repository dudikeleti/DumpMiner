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
    /// <summary>Closes the day once <paramref name="export"/> is done, and keeps the book locked meanwhile.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Close(DayBook book, Task export, ManualResetEventSlim locked)
    {
        lock (book)
        {
            locked.Set();
            Task.WaitAll(export);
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
