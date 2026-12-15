// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.UnoptimizedCorpus;

/// <summary>An archive of invoices, behind a gate that a compaction holds while it waits an hour for the disk.</summary>
public sealed class InvoiceArchive
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _compactions;

    public static InvoiceArchive Instance { get; } = new();

    /// <summary>The compaction and reads in flight, as a server keeps the requests it serves.</summary>
    public static List<Task> InFlight { get; } = [];

    public async Task CompactAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Delay(TimeSpan.FromHours(1)).ConfigureAwait(false);
            _compactions++;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<int> ReadAsync(int invoice)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return invoice + _compactions;
        }
        finally
        {
            _gate.Release();
        }
    }
}
