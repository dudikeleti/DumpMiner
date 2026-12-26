// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;

namespace DumpMiner.Corpus.Scenarios.BoxOffice;

/// <summary>Seats that a customer has for a quarter of an hour, to pay for them.</summary>
internal sealed class SeatHold
{
    private readonly System.Threading.Timer _expiry;

    public SeatHold(int number)
    {
        Number = number;
        _expiry = new System.Threading.Timer(Expire, state: null, TimeSpan.FromMinutes(15), Timeout.InfiniteTimeSpan);
    }

    /// <summary>The holds that nobody paid for yet.</summary>
    public static ConcurrentDictionary<int, SeatHold> Open { get; } = new();

    public int Number { get; }

    public byte[] SeatMap { get; } = new byte[4_000];

    public static void Take(int number) => Open[number] = new SeatHold(number);

    // The defect, unless the timer is stopped: it keeps the hold until it goes off.
    public static void Pay(int number, bool stopTimer)
    {
        if (Open.TryRemove(number, out SeatHold? hold) && stopTimer)
        {
            hold._expiry.Dispose();
        }
    }

    private void Expire(object? state) => Open.TryRemove(Number, out _);
}
