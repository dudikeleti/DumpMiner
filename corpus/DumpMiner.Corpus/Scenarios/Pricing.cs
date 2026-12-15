// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Pricing;

internal static class PriceFeed
{
    public static event EventHandler<decimal>? PriceChanged;

    public static void Publish(decimal price) => PriceChanged?.Invoke(null, price);
}

internal sealed class PriceWidget
{
    public const int BufferSize = 4096;

    private readonly byte[] _buffer = new byte[BufferSize];

    public PriceWidget() => PriceFeed.PriceChanged += OnPriceChanged;

    public decimal LastPrice { get; private set; }

    // The defect: closing the widget does not unsubscribe from PriceFeed.PriceChanged.
    public void Close() => LastPrice = 0;

    private void OnPriceChanged(object? sender, decimal price)
    {
        LastPrice = price;
        _buffer[0] = (byte)price;
    }
}

internal static class Dashboard
{
    /// <summary>Widgets on screen. Each is subscribed to price changes on purpose.</summary>
    public static readonly List<PriceWidget> Open = [];
}

/// <summary>Recalculates a price by moving it toward a target until two estimates agree.</summary>
internal static class PriceSolver
{
    public const double Tolerance = 0.0001;

    private static int _running;

    /// <summary>The recalculations that started.</summary>
    public static int Running => Volatile.Read(ref _running);

    // The defect: each estimate overshoots the target by as much as the last one fell short, so the estimates swing
    // between two prices and never come within the tolerance, and the loop never ends.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double Converge(double price, double target)
    {
        Interlocked.Increment(ref _running);
        double next = (2 * target) - price;
        while (Math.Abs(next - price) > Tolerance)
        {
            (price, next) = (next, (2 * target) - next);
        }

        return next;
    }
}
