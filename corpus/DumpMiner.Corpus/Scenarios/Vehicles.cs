// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;

namespace DumpMiner.Corpus.Scenarios.Vehicles;

/// <summary>
/// Matches each reading a vehicle sends to the call that expects it: an async method of a generic type that is itself
/// generic. The defect: <see cref="Forget"/> drops the readings that are still expected, whose calls then wait forever.
/// </summary>
internal sealed class ReadingTable<TKey, TValue>
    where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, TaskCompletionSource<TValue>> _expected = new();

    public async Task<TResult> ReadAsync<TResult>(TKey key, Func<TValue, TResult> convert)
    {
        var reading = new TaskCompletionSource<TValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        _expected[key] = reading;
        TValue value = await reading.Task.ConfigureAwait(false);
        return convert(value);
    }

    public void Forget() => _expected.Clear();
}

/// <summary>Reads odometers through an async method that returns a <c>ValueTask</c>, because most readings are cached.</summary>
internal sealed class Odometer
{
    private readonly Dictionary<int, double> _cached = [];
    private TaskCompletionSource<double>? _asked;

    public async ValueTask<double> ReadKilometresAsync(int vehicle)
    {
        if (_cached.TryGetValue(vehicle, out double known))
        {
            return known;
        }

        _asked = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        double kilometres = await _asked.Task.ConfigureAwait(false);
        _cached[vehicle] = kilometres;
        return kilometres;
    }

    /// <summary>The defect: forgets the reading that was asked for, as when the vehicle goes out of range.</summary>
    public void Disconnect() => _asked = null;
}

/// <summary>Builds the report of a trip from the odometer.</summary>
internal static class TripReport
{
    public static readonly List<Task> InFlight = [];

    public static async Task<string> BuildAsync(Odometer odometer, int vehicle)
    {
        double start = 12.5;
        double end = await odometer.ReadKilometresAsync(vehicle).ConfigureAwait(false);
        return $"{end - start:F1} km";
    }
}

/// <summary>An area a vehicle can enter: a struct with an async method, whose copy the call keeps.</summary>
internal readonly struct GeoFence(string area, Task<string> entered)
{
    public static readonly List<Task> InFlight = [];

    private readonly string _area = area;
    private readonly Task<string> _entered = entered;

    public async Task<string> WaitForEntryAsync()
    {
        string vehicle = await _entered.ConfigureAwait(false);
        return $"{vehicle} entered {_area}";
    }
}

/// <summary>
/// Sends a message over an uplink that fails: the call waits in a <c>catch</c> block, at its second await, for a
/// back-off that nothing ends.
/// </summary>
internal static class Uplink
{
    private static int s_backingOff;

    public static readonly List<Task> InFlight = [];

    public static int BackingOff => Volatile.Read(ref s_backingOff);

    public static async Task<int> SendWithRetryAsync(string message, Task backOff)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await TransmitAsync(message).ConfigureAwait(false);
                return attempt;
            }
            catch (IOException)
            {
                Interlocked.Increment(ref s_backingOff);
                await backOff.ConfigureAwait(false);
            }
        }
    }

    private static async Task TransmitAsync(string message)
    {
        await Task.Yield();
        throw new IOException($"No signal for {message}.");
    }
}

/// <summary>Sends commands to vehicles. The task it awaits comes from a method that is not async.</summary>
internal static class VehicleCommands
{
    public static readonly List<Task> InFlight = [];

    public static async Task<bool> UnlockAsync(int vehicle)
    {
        string answer = await AskAsync($"unlock {vehicle}").ConfigureAwait(false);
        return answer == "unlocked";
    }

    private static Task<string> AskAsync(string command) =>
        new TaskCompletionSource<string>(command, TaskCreationOptions.RunContinuationsAsynchronously).Task;
}

/// <summary>
/// The firmware that vehicles download, one at a time. The defect: a download of a version that was withdrawn returns
/// without releasing the gate.
/// </summary>
internal sealed class FirmwareStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, byte[]> _images = new() { ["4.2"] = new byte[128] };

    public static readonly List<Task> InFlight = [];

    public static FirmwareStore Instance { get; } = new();

    public async Task<int> DownloadAsync(string version, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (!_images.TryGetValue(version, out byte[]? image))
        {
            return 0;
        }

        await Task.Yield();
        _gate.Release();
        return image.Length;
    }
}

/// <summary>The fleet's start: requests wait until it is ready, which nothing says once the start failed.</summary>
internal static class FleetStart
{
    public static readonly List<Task> InFlight = [];

    public static readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static async Task<(int Vehicle, DateTimeOffset At, string Status)> StatusAsync(int vehicle, DateTimeOffset at)
    {
        (int Vehicle, DateTimeOffset At, string Status) status = (vehicle, at, "parked");
        await Ready.Task.ConfigureAwait(false);
        return status;
    }
}

/// <summary>Calls that wait for a reason: a trip that ends in an hour, and readings that a static table still expects.</summary>
internal static class LiveTelemetry
{
    public static readonly List<Task> InFlight = [];

    public static readonly ReadingTable<string, int> Expected = new();

    public static async Task<string> FollowTripAsync(TimeSpan duration)
    {
        await Task.Delay(duration).ConfigureAwait(false);
        return "arrived";
    }

    public static async Task<int> ReadFuelAsync(string vehicle) => await Expected.ReadAsync(vehicle, static litres => litres * 2).ConfigureAwait(false);
}
