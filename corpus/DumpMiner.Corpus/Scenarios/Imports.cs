// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Imports;

internal static class PriceParser
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal Parse(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);
}

internal static class ImportJob
{
    /// <summary>Errors of the rows the job skipped, kept for the import report.</summary>
    public static readonly List<FormatException> Rejected = [];

    /// <summary>Sums the prices it can parse and skips the rest.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal Run(IEnumerable<string> rows)
    {
        decimal total = 0;
        foreach (string row in rows)
        {
            try
            {
                total += PriceParser.Parse(row);
            }
            catch (FormatException ex)
            {
                Rejected.Add(ex);
            }
        }

        return total;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void WaitForNextBatch(ManualResetEventSlim nextBatch) => nextBatch.Wait();
}

internal static class RetryPolicy
{
    /// <summary>Parses a row, and if it cannot, waits inside the handler for a signal to retry.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal ParseOrWaitForRetry(string row, ManualResetEventSlim waiting, ManualResetEventSlim retry)
    {
        try
        {
            return PriceParser.Parse(row);
        }
        catch (FormatException)
        {
            waiting.Set();
            retry.Wait();
            return 0;
        }
    }
}
