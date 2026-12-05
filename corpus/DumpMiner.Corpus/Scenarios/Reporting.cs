// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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
