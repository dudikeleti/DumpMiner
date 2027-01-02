// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Threading.Channels;

namespace DumpMiner.Corpus.Scenarios.DepartureBoards;

/// <summary>A change that a board shows.</summary>
internal sealed record Departure(string Train, int Platform);

/// <summary>What one browser that shows a board still has to get.</summary>
internal sealed class BoardListener
{
    public Channel<Departure> Updates { get; } = Channel.CreateBounded<Departure>(new BoundedChannelOptions(50) { FullMode = BoundedChannelFullMode.DropOldest });
}

/// <summary>Sends each change to every browser that shows a board.</summary>
internal sealed class BoardHub
{
    public static readonly BoardHub Instance = new();

    private readonly List<BoardListener> _listeners = [];

    /// <summary>Sends a browser its changes. It forgets the browser only when the changes end, which is not how a browser leaves.</summary>
    /// <param name="write">Sends one change over the browser's connection.</param>
    /// <param name="left">Cancelled once the browser has gone.</param>
    public async Task ServeAsync(Func<Departure, Task> write, CancellationToken left)
    {
        var listener = new BoardListener();
        lock (_listeners)
        {
            _listeners.Add(listener);
        }

        await foreach (Departure change in listener.Updates.Reader.ReadAllAsync(left))
        {
            await write(change);
        }

        lock (_listeners)
        {
            _listeners.Remove(listener);
        }
    }

    public void Publish(Departure change)
    {
        lock (_listeners)
        {
            foreach (BoardListener listener in _listeners)
            {
                listener.Updates.Writer.TryWrite(change);
            }
        }
    }
}

/// <summary>The drivers' tablets that get notices, by the driver's name.</summary>
internal static class Tablets
{
    public static readonly ConcurrentDictionary<string, ChannelWriter<string>> Outboxes = new();

    public static async Task ServeAsync(string driver, Func<string, Task> write, CancellationToken left)
    {
        Channel<string> outbox = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        Outboxes[driver] = outbox.Writer;
        while (await outbox.Reader.WaitToReadAsync(left))
        {
            while (outbox.Reader.TryRead(out string? notice))
            {
                await write(notice);
            }
        }

        Outboxes.TryRemove(driver, out _);
    }

    public static void Publish(string notice)
    {
        foreach (ChannelWriter<string> outbox in Outboxes.Values)
        {
            outbox.TryWrite(notice);
        }
    }
}

/// <summary>Counts the passengers of each station; one loop empties the channels of all of them now and then.</summary>
internal static class PassengerCounts
{
    public static readonly ConcurrentDictionary<string, Channel<int>> ByStation = new();

    public static void Count(string station, int passengers) =>
        ByStation.GetOrAdd(station, static _ => Channel.CreateUnbounded<int>()).Writer.TryWrite(passengers);

    public static async Task SaveAsync(TimeSpan period)
    {
        while (true)
        {
            await Task.Delay(period);
            foreach (Channel<int> counts in ByStation.Values)
            {
                while (counts.Reader.TryRead(out _))
                {
                }
            }
        }
    }
}
