// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.UnoptimizedCorpus;

/// <summary>
/// Serves requests for orders from a replica, which wait until the replica's database is open, and then sleeps for
/// good, as a program's main thread does to keep the process running. The defect: nothing ever opens the database, so
/// nothing completes <see cref="s_opened"/>, and every request waits forever.
/// </summary>
public static class ReplicaGateway
{
    /// <summary>Completed when the replica's database is open; set by <see cref="ServeAndSleep"/>.</summary>
    private static TaskCompletionSource<int>? s_opened;

    /// <summary>
    /// Starts <paramref name="requests"/> requests for orders and sleeps for good, keeping the task that completes when
    /// they all have. Compiled without optimizations, this frame keeps the new completion source in a slot of its own
    /// while it sleeps.
    /// </summary>
    public static void ServeAndSleep(int requests, Action started)
    {
        s_opened = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlight = new Task<int>[requests];
        for (int order = 0; order < requests; order++)
        {
            inFlight[order] = HandleRequestAsync(order);
        }

        Task all = Task.WhenAll(inFlight);
        SleepForever(all, started);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SleepForever(object keepAlive, Action started)
    {
        started();
        Thread.Sleep(-1);
        GC.KeepAlive(keepAlive);
    }

    private static async Task<int> HandleRequestAsync(int order) => await LoadOrderAsync(order).ConfigureAwait(false) + 1;

    private static async Task<int> LoadOrderAsync(int order) => await QueryDatabaseAsync(order).ConfigureAwait(false) + 1;

    private static async Task<int> QueryDatabaseAsync(int order) => await s_opened!.Task.ConfigureAwait(false) + order;
}
