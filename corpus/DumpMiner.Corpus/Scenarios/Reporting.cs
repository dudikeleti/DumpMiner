// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Reporting;

internal static class ReportCache
{
    // The defect: nothing ever removes entries.
    private static readonly List<byte[]> Entries = [];

    public static void Add(byte[] report) => Entries.Add(report);
}

/// <summary>Keeps the most recent reports and evicts the oldest once it holds <c>capacity</c> of them.</summary>
internal sealed class RecentReports(int capacity)
{
    private readonly int _capacity = capacity;
    private readonly Queue<byte[]> _entries = new(capacity);
    private int _evicted;

    public int Evicted => _evicted;

    public void Add(byte[] report)
    {
        if (_entries.Count == _capacity)
        {
            _entries.Dequeue();
            _evicted++;
        }

        _entries.Enqueue(report);
    }
}

internal static class ReportArchive
{
    public const int Capacity = 64;

    public static readonly RecentReports Recent = new(Capacity);
}

/// <summary>Work that ends, but takes minutes: the totals of a quarter's ledger and the checksum of its archive.</summary>
internal static class QuarterlyReport
{
    /// <summary>The ledger entries a quarter's totals add up, one at a time.</summary>
    public const long LedgerEntries = 40_000_000_000;

    /// <summary>The bytes of the archive the checksum reads.</summary>
    public const long ArchiveBytes = 60_000_000_000;

    private static int _running;

    /// <summary>The computations that started.</summary>
    public static int Running => Volatile.Read(ref _running);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long TotalLedger()
    {
        Interlocked.Increment(ref _running);
        long total = 0;
        for (long entry = 0; entry < LedgerEntries; entry++)
        {
            total += entry % 97;
        }

        return total;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static uint ChecksumArchive()
    {
        Interlocked.Increment(ref _running);
        uint checksum = 0;
        for (long offset = 0; offset < ArchiveBytes; offset++)
        {
            checksum = (checksum >> 1) ^ ((uint)offset * 0x9E37_79B9u);
        }

        return checksum;
    }
}
