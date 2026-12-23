// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using System.Threading.Tasks.Sources;

namespace DumpMiner.Corpus.Scenarios.Feeds;

/// <summary>
/// Sends each client session its updates, which a publisher writes to the session's channel. The defect: <see cref="Open"/>
/// makes a channel for a session but, when the topic has no publisher, drops its writer without completing it, so the
/// session waits for an update that nothing can write.
/// </summary>
internal static class SessionFeed
{
    public static readonly List<Task> InFlight = [];

    /// <summary>The publishers of the topics that have one, each with the writers of the sessions that follow it.</summary>
    public static readonly ConcurrentDictionary<string, List<ChannelWriter<string>>> Publishers = new();

    public static void Open(string topic)
    {
        Channel<string> updates = Channel.CreateUnbounded<string>();
        if (Publishers.TryGetValue(topic, out List<ChannelWriter<string>>? sessions))
        {
            sessions.Add(updates.Writer);
        }

        InFlight.Add(WaitForUpdateAsync(updates.Reader));
    }

    public static async Task<string> WaitForUpdateAsync(ChannelReader<string> updates)
    {
        string update = await updates.ReadAsync().ConfigureAwait(false);
        return update.Trim();
    }
}

/// <summary>Relays the alarms of a device that said it is ready. The defect is that of <see cref="SessionFeed"/>.</summary>
internal static class AlarmRelay
{
    public static readonly List<Task> InFlight = [];

    /// <summary>The devices that raise alarms.</summary>
    public static readonly List<ChannelWriter<string>> Devices = [];

    public static void Open(bool connected)
    {
        Channel<string> alarms = Channel.CreateUnbounded<string>();
        if (connected)
        {
            Devices.Add(alarms.Writer);
        }

        var ready = new Acknowledgement();
        ready.Receive(true);
        InFlight.Add(RelayAsync(ready, alarms.Reader));
    }

    // Its first await is over, and was of a ValueTask that is smaller than the one it waits for now.
    public static async Task<string> RelayAsync(Acknowledgement ready, ChannelReader<string> alarms)
    {
        if (!await ready.Received.ConfigureAwait(false))
        {
            return string.Empty;
        }

        string alarm = await alarms.ReadAsync().ConfigureAwait(false);
        return alarm.Trim();
    }
}

/// <summary>Follows the prices of a symbol for as long as its feed writes them. The defect is that of <see cref="SessionFeed"/>.</summary>
internal static class PriceTicker
{
    public static readonly List<Task> InFlight = [];

    /// <summary>The feeds that write prices.</summary>
    public static readonly List<ChannelWriter<decimal>> Feeds = [];

    public static void Open(bool connected)
    {
        Channel<decimal> prices = Channel.CreateBounded<decimal>(16);
        if (connected)
        {
            Feeds.Add(prices.Writer);
        }

        InFlight.Add(FollowAsync(prices.Reader));
    }

    public static async Task<decimal> FollowAsync(ChannelReader<decimal> prices)
    {
        decimal last = 0;
        await foreach (decimal price in prices.ReadAllAsync().ConfigureAwait(false))
        {
            last = price;
        }

        return last;
    }
}

/// <summary>The acknowledgement of one command, which its sender awaits without allocating a task.</summary>
internal sealed class Acknowledgement : IValueTaskSource<bool>
{
    // Not readonly: the core is a mutable struct.
    private ManualResetValueTaskSourceCore<bool> _core = new() { RunContinuationsAsynchronously = true };

    public ValueTask<bool> Received => new(this, _core.Version);

    public void Receive(bool accepted) => _core.SetResult(accepted);

    bool IValueTaskSource<bool>.GetResult(short token) => _core.GetResult(token);

    ValueTaskSourceStatus IValueTaskSource<bool>.GetStatus(short token) => _core.GetStatus(token);

    void IValueTaskSource<bool>.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) =>
        _core.OnCompleted(continuation, state, token, flags);
}

/// <summary>
/// Sends commands to a device and matches each acknowledgement to its command. The defect: <see cref="Reset"/> forgets
/// the commands that the device has not acknowledged, whose senders then wait forever.
/// </summary>
internal sealed class DeviceLink
{
    private readonly ConcurrentDictionary<int, Acknowledgement> _expected = new();
    private int _lastCommand;

    public static readonly List<Task> InFlight = [];

    /// <summary>The link that is still up.</summary>
    public static DeviceLink Current { get; } = new();

    public async Task<bool> SendAsync(string command)
    {
        int id = Interlocked.Increment(ref _lastCommand);
        var acknowledgement = new Acknowledgement();
        _expected[id] = acknowledgement;
        bool accepted = await acknowledgement.Received.ConfigureAwait(false);
        _expected.TryRemove(id, out _);
        return accepted && command.Length > 0;
    }

    public void Acknowledge(int id, bool accepted)
    {
        if (_expected.TryGetValue(id, out Acknowledgement? acknowledgement))
        {
            acknowledgement.Receive(accepted);
        }
    }

    public void Reset() => _expected.Clear();
}

/// <summary>Reads what other processes send over loopback connections, which stay open and silent.</summary>
internal static class SocketFeed
{
    public static readonly List<Task> InFlight = [];
    private static readonly List<Socket> s_senders = [];

    public static void Open(int connections)
    {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen();
        for (int i = 0; i < connections; i++)
        {
            var receiver = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            receiver.Connect(listener.LocalEndPoint!);
            s_senders.Add(listener.Accept());
            InFlight.Add(ReceiveAsync(new NetworkStream(receiver, ownsSocket: true)));
        }
    }

    public static async Task<int> ReceiveAsync(NetworkStream stream)
    {
        byte[] buffer = new byte[256];
        return await stream.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
    }
}

/// <summary>Reads frames from pipes whose writers a static list keeps.</summary>
internal static class PipeFeed
{
    public static readonly List<Task> InFlight = [];
    private static readonly List<PipeWriter> s_writers = [];

    public static void Open()
    {
        var pipe = new Pipe();
        s_writers.Add(pipe.Writer);
        InFlight.Add(ReadFrameAsync(pipe.Reader));
    }

    public static async Task<long> ReadFrameAsync(PipeReader reader)
    {
        ReadResult frame = await reader.ReadAsync().ConfigureAwait(false);
        return frame.Buffer.Length;
    }
}

/// <summary>Refreshes a feed's token once an hour.</summary>
internal static class TokenRefresh
{
    public static readonly List<Task> InFlight = [];

    public static async Task RunAsync(TimeSpan period)
    {
        using var timer = new PeriodicTimer(period);
        while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
        {
            GC.KeepAlive(timer);
        }
    }
}
