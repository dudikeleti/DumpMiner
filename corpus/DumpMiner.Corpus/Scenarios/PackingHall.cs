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
/// <summary>The customs forms of the parcels that leave the country.</summary>
internal sealed class CustomsForms
{
    private readonly TaskCompletionSource<string> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _requests;

    /// <summary>The forms that were asked for.</summary>
    public int Requests => Volatile.Read(ref _requests);

    /// <summary>Fills in a form for one parcel after another.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Fill()
    {
        for (int parcel = 1; ; parcel++)
        {
            GC.KeepAlive(Fetch(parcel));
        }
    }

    // The defect of CarrierLabels.Request, in the helper that this method leaves the waiting to.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Fetch(int parcel) => Blocking.Run(() => FetchAsync(parcel));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task<string> FetchAsync(int parcel)
    {
        Interlocked.Increment(ref _requests);
        string form = await _answer.Task.ConfigureAwait(false);
        return $"{form}-{parcel}";
    }
}

/// <summary>What many programs have to call an async method from one that is not.</summary>
internal static class Blocking
{
    private static readonly TaskFactory Factory = new(CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskContinuationOptions.None, TaskScheduler.Default);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static T Run<T>(Func<Task<T>> call) => Factory.StartNew(call).Unwrap().GetAwaiter().GetResult();
}

/// <summary>The lines of the lists of what each lorry brings.</summary>
internal sealed class Manifests
{
    private readonly TaskCompletionSource<string> _next = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _loading;

    /// <summary>The lists that wait for their second line.</summary>
    public int Loading => Volatile.Read(ref _loading);

    // The defect: the async stream is read by a loop that is not, which blocks a thread of the pool between two lines.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Load(int lorry)
    {
        int parcels = 0;
        foreach (string line in LinesAsync(lorry).ToBlockingEnumerable())
        {
            parcels += line.Length;
        }

        return parcels;
    }

    private async IAsyncEnumerable<string> LinesAsync(int lorry)
    {
        yield return $"lorry {lorry}";
        Interlocked.Increment(ref _loading);
        yield return await _next.Task.ConfigureAwait(false);
    }
}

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
