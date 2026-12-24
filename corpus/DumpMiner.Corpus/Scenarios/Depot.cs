// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.Messaging;

namespace DumpMiner.Corpus.Scenarios.Depot;

/// <summary>A parcel depot, which stops when its token is canceled.</summary>
internal static class App
{
    public static readonly CancellationTokenSource Stopping = new();
}

/// <summary>Where parcels are, as the vans report it.</summary>
internal static class Tracking
{
    public static readonly Subject<Position> Positions = new();
}

internal readonly record struct Position(int Parcel, double Latitude, double Longitude);

internal sealed record ParcelMoved(int Parcel);

internal sealed record RateChanged(decimal Rate);

/// <summary>The program's own event aggregator: what handles each type of message.</summary>
internal static class Bus
{
    public static readonly Dictionary<Type, List<Delegate>> Handlers = [];

    public static void Subscribe<T>(Action<T> handler)
    {
        if (!Handlers.TryGetValue(typeof(T), out List<Delegate>? handlers))
        {
            Handlers.Add(typeof(T), handlers = []);
        }

        handlers.Add(handler);
    }

    public static void Publish<T>(T message) => Handlers.GetValueOrDefault(typeof(T))?.ForEach(h => ((Action<T>)h)(message));
}

/// <summary>Work on one parcel. Finishing it ends none of its subscriptions, which is the defect.</summary>
internal abstract class Job(int size)
{
    public const int LabelSize = 4096;

    public static readonly List<Job> Running = [];

    private readonly byte[] _label = new byte[size];

    public void Finish() => Running.Remove(this);

    protected void Stop() => _label[0]++;
}

/// <summary>Registers a method with the depot's token.</summary>
internal sealed class ScanJob : Job
{
    public ScanJob()
        : base(LabelSize) => App.Stopping.Token.Register(Stop);
}

/// <summary>Registers a static lambda and passes itself as its state.</summary>
internal sealed class SortJob : Job
{
    public SortJob()
        : base(LabelSize) => App.Stopping.Token.Register(static job => ((SortJob)job!).Stop(), this);
}

/// <summary>Registers a lambda that captures a variable, with a callback that takes a state.</summary>
internal sealed class LoadJob : Job
{
    private int _parcel;

    public LoadJob(int parcel)
        : base(LabelSize) =>
        App.Stopping.Token.Register(
            state =>
            {
                _parcel = parcel;
                Stop();
            },
            null);

    public int Parcel => _parcel;
}

/// <summary>Follows its parcel through a query over a subject.</summary>
internal sealed class TrackJob : Job
{
    public TrackJob(int parcel)
        : base(LabelSize) => Tracking.Positions.Where(p => p.Parcel == parcel).Select(static p => p.Latitude).Subscribe(OnMoved);

    private void OnMoved(double latitude) => Stop();
}

/// <summary>Is a recipient of a messenger that keeps strong references.</summary>
internal sealed class ScreenJob : Job, IRecipient<ParcelMoved>
{
    public ScreenJob()
        : base(LabelSize) => StrongReferenceMessenger.Default.RegisterAll(this);

    public void Receive(ParcelMoved message) => Stop();
}

/// <summary>Handles a message of the program's own event aggregator.</summary>
internal sealed class BillJob : Job
{
    public new const int LabelSize = 32 * 1024;

    public BillJob()
        : base(LabelSize) => Bus.Subscribe<RateChanged>(OnRateChanged);

    private void OnRateChanged(RateChanged message) => Stop();
}

/// <summary>Has a token of its own that the depot's cancels, and never disposes its source.</summary>
internal sealed class CallJob : Job
{
    private readonly CancellationTokenSource _hangUp = CancellationTokenSource.CreateLinkedTokenSource(App.Stopping.Token);

    public CallJob()
        : base(LabelSize)
    {
    }

    public bool HungUp => _hangUp.IsCancellationRequested;
}

/// <summary>Code that waits until the depot stops. Nothing but the token leads to most of the calls that wait.</summary>
internal static class UntilStopped
{
    public static async Task WithDelay(int dock)
    {
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, App.Stopping.Token);
        }
        finally
        {
            Docks.Close(dock);
        }
    }

    public static async Task WithSemaphore(int dock)
    {
        try
        {
            await Docks.Free.WaitAsync(App.Stopping.Token);
        }
        finally
        {
            Docks.Close(dock);
        }
    }

    public static async Task WithSource(int dock)
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration registration = App.Stopping.Token.Register(() => stopped.TrySetResult());
        await stopped.Task;
        Docks.Close(dock);
    }

    public static async Task WithObject(int dock)
    {
        using var signal = new StopSignal();
        await signal.Stopped;
        Docks.Close(dock);
    }
}

internal sealed class StopSignal : IDisposable
{
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenRegistration _registration;

    public StopSignal() => _registration = App.Stopping.Token.Register(static signal => ((StopSignal)signal!)._stopped.TrySetResult(), this);

    public Task Stopped => _stopped.Task;

    public void Dispose() => _registration.Dispose();
}

internal static class Docks
{
    public static readonly SemaphoreSlim Free = new(0);

    private static int _closed;

    public static void Close(int dock) => Interlocked.Add(ref _closed, dock);

    public static void Leave() => Free.Release();
}

/// <summary>What the clerks can type. Only the table holds the commands, and it is meant to.</summary>
internal sealed class Command(string name)
{
    public static readonly Dictionary<string, Action<string>> Table = [];

    private int _runs;

    public string Name { get; } = name;

    public static void Add(string name) => Table.Add(name, new Command(name).Run);

    private void Run(string arguments) => _runs += arguments.Length;
}

/// <summary>A label that waits to be printed. Only the queue holds it, until its turn comes.</summary>
internal sealed class Print
{
    public const int Size = 16 * 1024;

    public static readonly Queue<Action> Waiting = [];

    private readonly byte[] _page = new byte[Size];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Add() => Waiting.Enqueue(new Print().Run);

    private void Run() => _page[0]++;
}
