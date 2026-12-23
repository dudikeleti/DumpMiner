// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;

namespace DumpMiner.Corpus.Scenarios.Parcels;

/// <summary>What the desk asks of a carrier.</summary>
internal interface ICarrier
{
    Task<string> LocateAsync(int parcel);

    ValueTask<int> WeighAsync(int parcel);

    Task ConfirmAsync(int parcel);

    Task<int> PriceAsync(int parcel);

    Task InsureAsync(int parcel);
}

/// <summary>A carrier's service, whose methods are not async: each returns the task of the reply it asked for.</summary>
internal sealed class CarrierClient : ICarrier
{
    /// <summary>The replies to confirmations that the carrier still owes.</summary>
    public static readonly ConcurrentDictionary<int, TaskCompletionSource> Expected = new();

    // The defect: nothing keeps the source of the reply, so the reply cannot come.
    public Task<string> LocateAsync(int parcel) => Reply<string>();

    public ValueTask<int> WeighAsync(int parcel) => new(Reply<int>());

    public Task ConfirmAsync(int parcel) => Expected.GetOrAdd(parcel, static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    // Awaits nothing itself, but what it returns is not the task it got.
    public Task<int> PriceAsync(int parcel) => WeighAsync(parcel).AsTask();

    public Task InsureAsync(int parcel) => SignAsync(parcel);

    private static async Task<string> SignAsync(int parcel) => $"{parcel}: {await Reply<string>()}";

    public static Task<T> Reply<T>() => new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
}

/// <summary>Looks records up by a key, through a method of a generic type that is not async.</summary>
internal sealed class Registry<TRecord>
{
    private readonly List<string> _asked = [];

    public Task<TRecord> FindAsync(string key)
    {
        _asked.Add(key);
        return CarrierClient.Reply<TRecord>();
    }
}

/// <summary>Answers questions about parcels, through services that only return the tasks of others.</summary>
internal sealed class ParcelDesk(ICarrier carrier)
{
    private readonly Registry<string> _owners = new();

    public async Task<string> TrackAsync(int parcel) => $"{parcel} is at {await carrier.LocateAsync(parcel)}";

    public async Task<bool> IsHeavyAsync(int parcel) => await carrier.WeighAsync(parcel) > 30;

    public async Task<string> OwnerAsync(int parcel) => $"{parcel} belongs to {await _owners.FindAsync($"parcel-{parcel}")}";

    public async Task<int> BillAsync(int parcel) => await carrier.PriceAsync(parcel) + 1;

    public async Task CoverAsync(int parcel) => await carrier.InsureAsync(parcel);

    public async Task HandOverAsync(int parcel) => await carrier.ConfirmAsync(parcel);
}

/// <summary>Sorts parcels at night, on a thread of its own that blocks in its async methods.</summary>
internal sealed class NightSort(int perBelt)
{
    public static readonly ManualResetEventSlim Scanning = new();

    public async Task<int> SortAsync(int belts)
    {
        int sorted = 0;
        for (int belt = 1; belt <= belts; belt++)
        {
            sorted += await CountAsync(belt);
        }

        return sorted;
    }

    // Not async: it returns the task of the method that is.
    public Task<int> CountAsync(int belt) => ScanAsync(belt);

    public async Task<int> ScanAsync(int belt)
    {
        int seen = belt * perBelt;
        Scanning.Set();
        Thread.Sleep(TimeSpan.FromHours(1));
        await Task.Yield();
        return seen;
    }
}
