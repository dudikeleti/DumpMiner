// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Dispatching;

/// <summary>The orders that are ready for a courier.</summary>
internal static class OrderDesk
{
    private static readonly Queue<int> Ready = new(Enumerable.Range(1, 1_000));
    private static readonly List<int> OnTheWay = [];

    /// <summary>A courier's work: takes an order along as soon as it is ready.</summary>
    public static void Deliver(int order)
    {
        Waiting.Until(Ready.Contains, order);
        OnTheWay.Add(order);
    }
}

/// <summary>Waits for what has no event to wait for.</summary>
internal static class Waiting
{
    private static int _running;

    public static int Running => _running;

    /// <summary>The bug: asks again and again, without a pause between two questions.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Until(Func<int, bool> happened, int what)
    {
        Interlocked.Increment(ref _running);
        while (!happened(what))
        {
        }
    }
}

/// <summary>Three years of the meters of a town, one reading a second for each of 10,000 households.</summary>
internal static class MeterArchive
{
    private const int Households = 10_000;
    private const int Seconds = 3 * 365 * 24 * 60 * 60;

    public static IEnumerable<int> Readings { get; } = Enumerable.Repeat(Enumerable.Range(0, Seconds), Households).SelectMany(Enumerable.AsEnumerable);
}

/// <summary>Notes how long each query of a report takes: a step that every query goes through.</summary>
internal static class QueryLog
{
    private static readonly List<(string Query, TimeSpan Took)> Queries = [];

    private static int _running;

    public static int Running => _running;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Timed(string name, Func<int> query)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        Interlocked.Increment(ref _running);
        int result = query();
        lock (Queries)
        {
            Queries.Add((name, System.Diagnostics.Stopwatch.GetElapsedTime(started)));
        }

        return result;
    }
}
