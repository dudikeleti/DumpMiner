// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Packing;

/// <summary>A packing station: a thread of its own that packs parcels one after the other.</summary>
internal sealed class PackingStation(CarrierLabels labels)
{
    private readonly CarrierLabels _labels = labels;

    /// <summary>Packs parcels until the shift ends; each needs a label from the carrier before the next can start.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Pack()
    {
        for (int parcel = 1; ; parcel++)
        {
            GC.KeepAlive(_labels.Request(parcel));
        }
    }
}

/// <summary>Asks a carrier for the labels of parcels; the carrier does not answer.</summary>
internal sealed class CarrierLabels
{
    private readonly TaskCompletionSource<string> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _requests;

    /// <summary>The labels that were asked for.</summary>
    public int Requests => Volatile.Read(ref _requests);

    // The defect: a call that looks synchronous holds its thread for as long as the carrier takes to answer.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Request(int parcel) => RequestAsync(parcel).GetAwaiter().GetResult();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task<string> RequestAsync(int parcel)
    {
        Interlocked.Increment(ref _requests);
        string label = await _answer.Task.ConfigureAwait(false);
        return $"{label}-{parcel}";
    }
}

/// <summary>
/// A lane of the returns desk: a thread of its own that runs the async loop of the lane from start to end, so that the
/// program can start, name and join the lane as one thing.
/// </summary>
internal sealed class ReturnsLane
{
    // Nothing is returned today.
    private readonly SemaphoreSlim _returned = new(initialCount: 0);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Open() => TakeInAsync().GetAwaiter().GetResult();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task TakeInAsync()
    {
        while (true)
        {
            await _returned.WaitAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>Conveyor belts, a thread each, that a completion source starts together once the hall opens.</summary>
internal sealed class ConveyorBelts
{
    // A signal in the form of a task: no async method is behind it.
    private readonly TaskCompletionSource _hallOpens = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Run() => _hallOpens.Task.Wait();
}

/// <summary>Sorting tables, a thread each, that spread the parcels of a round over the thread pool and wait for all.</summary>
internal static class SortingTables
{
    private const int Chutes = 2;

    // The round never ends.
    private static readonly ManualResetEvent RoundEnds = new(initialState: false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Sort()
    {
        var chutes = new Task[Chutes];
        for (int i = 0; i < chutes.Length; i++)
        {
            chutes[i] = Task.Run(Empty);
        }

        Task.WaitAll(chutes);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Empty() => RoundEnds.WaitOne();
}
