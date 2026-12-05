// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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
