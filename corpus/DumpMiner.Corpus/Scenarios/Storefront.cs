// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Storefront;

/// <summary>
/// The prices of the store, behind a gate that lets one call at a time read or refresh them. The defect: a refresh of a
/// product that the price feed does not list returns without releasing the gate, so every call after it waits forever.
/// </summary>
internal sealed class PriceBook
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, decimal> _prices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, decimal> _feed = new(StringComparer.Ordinal) { ["sku-0"] = 9.99m, ["sku-1"] = 4.50m };

    public static PriceBook Instance { get; } = new();

    public async Task<decimal?> RefreshAsync(string sku)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        if (!_feed.TryGetValue(sku, out decimal price))
        {
            return null;
        }

        _prices[sku] = price;
        _gate.Release();
        return price;
    }

    public async Task<decimal> QuoteAsync(string sku)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return _prices.GetValueOrDefault(sku);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The price of a product, for callers that cannot await.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public decimal Quote(string sku)
    {
        _gate.Wait();
        try
        {
            return _prices.GetValueOrDefault(sku);
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>
/// Exchange rates, behind a gate that lets one call at a time read or refresh them. The defect: the rates service
/// forgets a request without completing it, so the refresh that asked waits forever while it holds the gate.
/// </summary>
internal sealed class RateTable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, decimal> _rates = new(StringComparer.Ordinal) { ["EUR"] = 0.92m };

    public static RateTable Instance { get; } = new();

    public async Task RefreshAsync(string currency)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _rates[currency] = await RatesService.RequestAsync(currency).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<decimal> ConvertAsync(decimal amount, string currency)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return amount * _rates.GetValueOrDefault(currency, 1m);
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>The client of the rates service, which forgets every request: nothing keeps or completes its reply.</summary>
internal static class RatesService
{
    public static Task<decimal> RequestAsync(string currency) =>
        new TaskCompletionSource<decimal>(currency, TaskCreationOptions.RunContinuationsAsynchronously).Task;
}

/// <summary>The host of the store, which sleeps for good once the store runs, as a program's main thread does.</summary>
internal static class StoreHost
{
    /// <summary>Keeps the price book on its stack while it sleeps.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Run()
    {
        PriceBook prices = PriceBook.Instance;
        Thread.Sleep(Timeout.Infinite);
        GC.KeepAlive(prices);
    }
}

/// <summary>The calls the store serves, kept as a server keeps the requests in flight.</summary>
internal static class StoreCalls
{
    public static readonly List<Task> InFlight = [];
}
