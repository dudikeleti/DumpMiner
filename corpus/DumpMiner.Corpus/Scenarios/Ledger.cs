// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Ledger;

/// <summary>One parsed page of a ledger file: the raw page and its entries.</summary>
internal sealed class LedgerPage(byte[] raw, LedgerEntry[] entries)
{
    public byte[] Raw { get; } = raw;

    public LedgerEntry[] Entries { get; } = entries;
}

internal sealed class LedgerEntry(long account, decimal amount, string memo)
{
    public long Account { get; } = account;

    public decimal Amount { get; } = amount;

    public string Memo { get; } = memo;
}

/// <summary>Reconciles a ledger file: parses every page, then posts them to the database in one transaction.</summary>
internal static class Reconciliation
{
    public const int PageBytes = 4 * 1024 * 1024;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Run(int pages, int entriesPerPage, ManualResetEventSlim parsed, ManualResetEventSlim databaseFree)
    {
        var parsedPages = new LedgerPage[pages];
        for (int p = 0; p < pages; p++)
        {
            byte[] raw = new byte[PageBytes];
            Array.Fill(raw, (byte)('0' + (p % 10)));
            var entries = new LedgerEntry[entriesPerPage];
            for (int e = 0; e < entriesPerPage; e++)
            {
                entries[e] = new LedgerEntry((p * entriesPerPage) + e, e, $"Entry {e} of page {p}");
            }

            parsedPages[p] = new LedgerPage(raw, entries);
        }

        parsed.Set();

        // The transaction waits for the database, which stays busy until the process is dumped.
        databaseFree.Wait();
        GC.KeepAlive(parsedPages);
    }
}
