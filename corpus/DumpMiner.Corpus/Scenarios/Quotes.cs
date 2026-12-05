// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Quotes;

internal static class QuoteClient
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal GetQuote(Task<decimal> downstream, ref int blocked)
    {
        Interlocked.Increment(ref blocked);

        // The defect: blocking a pool thread on asynchronous work.
        return GetQuoteAsync(downstream).GetAwaiter().GetResult();
    }

    private static async Task<decimal> GetQuoteAsync(Task<decimal> downstream) => await downstream.ConfigureAwait(false) * 1.2m;
}
