// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Quotes;

internal static class QuoteClient
{
    private static int s_blocked;

    public static int Blocked => Volatile.Read(ref s_blocked);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal GetQuote(Task<decimal> downstream)
    {
        Interlocked.Increment(ref s_blocked);

        // The defect: blocking a pool thread on asynchronous work.
        return GetQuoteAsync(downstream).GetAwaiter().GetResult();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal GetIndicativeQuote(Task<decimal> downstream)
    {
        Interlocked.Increment(ref s_blocked);

        // The same defect, through Task.Result.
        return GetQuoteAsync(downstream).Result;
    }

    /// <summary>Handles a request the asynchronous way: no thread waits while the downstream call is pending.</summary>
    public static async Task<decimal> HandleRequestAsync(Task<decimal> downstream) => await GetQuoteAsync(downstream).ConfigureAwait(false);

    private static async Task<decimal> GetQuoteAsync(Task<decimal> downstream) => await downstream.ConfigureAwait(false) * 1.2m;
}
