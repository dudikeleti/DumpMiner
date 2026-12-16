// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Backoffice;

/// <summary>Cached quotes, behind a gate that a refresh holds while it waits an hour for the quote service.</summary>
internal sealed class QuoteCache
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, decimal> _quotes = new(StringComparer.Ordinal);

    public static QuoteCache Instance { get; } = new();

    public async Task RefreshAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Delay(TimeSpan.FromHours(1)).ConfigureAwait(false);
            _quotes.Clear();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<decimal> GetAsync(string sku)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return _quotes.GetValueOrDefault(sku);
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>Lets four exports at a time run; each takes an hour, so the others wait.</summary>
internal sealed class ExportThrottle
{
    public const int Slots = 4;

    private readonly SemaphoreSlim _slots = new(Slots, Slots);

    public static ExportThrottle Instance { get; } = new();

    public async Task<int> ExportAsync(int export)
    {
        await _slots.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Delay(TimeSpan.FromHours(1)).ConfigureAwait(false);
            return export;
        }
        finally
        {
            _slots.Release();
        }
    }
}

/// <summary>A journal that one thread flushes while it holds the gate, for an hour, so appends wait for the gate.</summary>
internal sealed class JournalWriter
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<string> _entries = [];

    public static JournalWriter Instance { get; } = new();

    public async Task AppendAsync(string entry)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _entries.Add(entry);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Writes the entries to a disk that takes an hour, holding the gate.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Flush()
    {
        _gate.Wait();
        try
        {
            Thread.Sleep(TimeSpan.FromHours(1));
            _entries.Clear();
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>
/// A queue of work whose consumers wait for a signal that each new item releases; the queue is empty, so they all wait
/// until work arrives.
/// </summary>
internal sealed class WorkQueue
{
    private readonly SemaphoreSlim _ready = new(0);
    private readonly ConcurrentQueue<string> _items = new();

    public static WorkQueue Instance { get; } = new();

    public void Enqueue(string item)
    {
        _items.Enqueue(item);
        _ready.Release();
    }

    public async Task<string?> DequeueAsync()
    {
        await _ready.WaitAsync().ConfigureAwait(false);
        return _items.TryDequeue(out string? item) ? item : null;
    }

    /// <summary>A consumer: takes items until the queue says there are none left.</summary>
    public async Task<int> ConsumeAsync()
    {
        int done = 0;
        while (await DequeueAsync().ConfigureAwait(false) is { } item)
        {
            done += item.Length;
        }

        return done;
    }
}

/// <summary>Replicates the store to a replica, one round at a time; an operator paused it, so the next round waits for the resume.</summary>
internal sealed class Replicator
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static Replicator Instance { get; } = new();

    public int Rounds { get; private set; }

    /// <summary>Holds the gate until <see cref="Resume"/>, so no round runs meanwhile.</summary>
    public async Task PauseAsync() => await _gate.WaitAsync().ConfigureAwait(false);

    public void Resume() => _gate.Release();

    public async Task ReplicateAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Rounds++;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>A search index whose rebuild failed and kept its gate; nothing has used the index since.</summary>
internal sealed class SearchIndex
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static SearchIndex Instance { get; } = new();

    public async Task<bool> RebuildAsync(string[] documents)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        if (documents.Length == 0)
        {
            return false;
        }

        _gate.Release();
        return true;
    }

    public async Task<int> SearchAsync(string term)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return term.Length;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>The vault, which a cash count holds for an hour; a deposit waits for it on its thread.</summary>
internal sealed class Vault
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static Vault Instance { get; } = new();

    public async Task CountAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Delay(TimeSpan.FromHours(1)).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Deposit(decimal amount)
    {
        _gate.Wait();
        try
        {
            Balance += amount;
        }
        finally
        {
            _gate.Release();
        }
    }

    public decimal Balance { get; private set; }
}

/// <summary>
/// The till, whose closing holds its gate while it deposits the day's takings in the vault, so postings wait for
/// the gate until the cash count lets the deposit in.
/// </summary>
internal sealed class Till
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private decimal _takings = 120m;

    public static Till Instance { get; } = new();

    public async Task PostAsync(decimal amount)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _takings += amount;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Closes the day: deposits the takings while it holds the gate, which it keeps in a local of its own.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Close()
    {
        SemaphoreSlim gate = _gate;
        gate.Wait();
        try
        {
            Vault.Instance.Deposit(_takings);
            _takings = 0;
        }
        finally
        {
            gate.Release();
        }
    }
}

/// <summary>
/// The general ledger, whose recalculation holds the gate while it waits an hour. The recalculation returns a pooled
/// <c>ValueTask</c>, so its call is a box that is not a task, which only the delay it awaits references.
/// </summary>
internal sealed class GeneralLedger
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private decimal _balance;

    public static GeneralLedger Instance { get; } = new();

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public async ValueTask RecalculateAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Delay(TimeSpan.FromHours(1)).ConfigureAwait(false);
            _balance = 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task PostAsync(decimal amount)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _balance += amount;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>The calls the back office serves, kept as a server keeps the requests in flight.</summary>
internal static class BackofficeCalls
{
    public static readonly List<Task> InFlight = [];
}
