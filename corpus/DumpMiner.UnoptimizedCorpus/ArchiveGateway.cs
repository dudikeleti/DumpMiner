// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.UnoptimizedCorpus;

/// <summary>
/// Serves requests for archived orders, which wait until the archive's database is open. The defect: nothing ever opens
/// it, so nothing completes <see cref="Opened"/>, and every request waits forever.
/// </summary>
public static class ArchiveGateway
{
    /// <summary>Completed when the archive's database is open.</summary>
    public static readonly TaskCompletionSource<int> Opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The requests in flight, as a server keeps the requests it serves.</summary>
    public static readonly List<Task<int>> InFlight = [];

    /// <summary>The task that completes when every request in flight has.</summary>
    public static Task<int[]>? All { get; private set; }

    /// <summary>Starts <paramref name="requests"/> requests for archived orders.</summary>
    public static void Serve(int requests)
    {
        for (int order = 0; order < requests; order++)
        {
            InFlight.Add(HandleRequestAsync(order));
        }

        All = Task.WhenAll(InFlight);
    }

    private static async Task<int> HandleRequestAsync(int order) => await LoadOrderAsync(order).ConfigureAwait(false) + 1;

    private static async Task<int> LoadOrderAsync(int order) => await QueryDatabaseAsync(order).ConfigureAwait(false) + 1;

    private static async Task<int> QueryDatabaseAsync(int order) => await Opened.Task.ConfigureAwait(false) + order;
}
