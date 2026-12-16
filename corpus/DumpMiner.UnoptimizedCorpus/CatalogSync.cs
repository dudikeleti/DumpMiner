// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.UnoptimizedCorpus;

/// <summary>
/// Syncs the catalog from the warehouse, one page load at a time. The defect: a full sync holds the gate while it awaits
/// the load of each page, and a load takes the same gate, so the first full sync waits for itself, and every load after
/// it waits for the gate.
/// </summary>
public sealed class CatalogSync
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static CatalogSync Instance { get; } = new();

    /// <summary>The syncs and loads in flight, as a server keeps the requests it serves.</summary>
    public static List<Task> InFlight { get; } = [];

    public async Task<int> SyncAllAsync(int pages)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            int loaded = 0;
            for (int page = 0; page < pages; page++)
            {
                loaded += await LoadPageAsync(page).ConfigureAwait(false);
            }

            return loaded;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<int> LoadPageAsync(int page)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return page + 1;
        }
        finally
        {
            _gate.Release();
        }
    }
}
