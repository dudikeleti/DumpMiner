// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.PrintShop;

/// <summary>What the shop did, in the order it did it.</summary>
internal sealed class AuditLog
{
    private readonly List<string> _entries = [];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Record(string entry)
    {
        lock (_entries)
        {
            _entries.Add(entry);
        }
    }

    /// <summary>Closes the log with <paramref name="lastLine"/>, which nothing may be recorded before.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Close(Action taken, Func<string> lastLine)
    {
        lock (_entries)
        {
            taken();
            _entries.Add(lastLine());
        }
    }
}

/// <summary>Prices that many orders read and few people change.</summary>
internal sealed class PriceList
{
    private readonly ReaderWriterLockSlim _gate = new();
    private readonly Dictionary<string, decimal> _prices = new() { ["poster"] = 12.50m, ["flyer"] = 0.18m };

    public int WaitingToWrite => _gate.WaitingWriteCount;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public decimal Of(string product)
    {
        _gate.EnterReadLock();
        try
        {
            return _prices[product];
        }
        finally
        {
            _gate.ExitReadLock();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Change(string product, decimal price, Action<string> record)
    {
        _gate.EnterWriteLock();
        try
        {
            _prices[product] = price;
            record($"{product} now costs {price}");
        }
        finally
        {
            _gate.ExitWriteLock();
        }
    }

    /// <summary>Prints the list from one state of the prices, with a task that writes the cover.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Print(Func<Task> cover)
    {
        _gate.EnterReadLock();
        try
        {
            cover().Wait();
        }
        finally
        {
            _gate.ExitReadLock();
        }
    }
}

/// <summary>A press that prints one job at a time until the job ends or is canceled.</summary>
internal sealed class Press(Action abort)
{
    private readonly object _state = new();
    private CancellationTokenRegistration _onCancel;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Start(CancellationToken cancellationToken) => _onCancel = cancellationToken.Register(abort);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Stop()
    {
        lock (_state)
        {
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Finish(Action taken)
    {
        lock (_state)
        {
            taken();
            _onCancel.Dispose();
        }
    }
}

/// <summary>Takes parcels to customers on a thread of its own.</summary>
internal sealed class Courier
{
    private readonly Queue<string> _parcels = new(["A-1001", "A-1002"]);

    public Thread? Worker { get; set; }

    public bool Stopping { get; private set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string? Next()
    {
        lock (_parcels)
        {
            return Stopping ? null : _parcels.Dequeue();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Stop(Action taken)
    {
        lock (_parcels)
        {
            Stopping = true;
            taken();
            Worker!.Join();
        }
    }
}

/// <summary>The day's sales, saved by code that has only an async form.</summary>
internal sealed class SalesLedger(Action<SalesLedger> write)
{
    private readonly List<decimal> _sales = Enumerable.Repeat(12.50m, 2).ToList();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public decimal Sum()
    {
        lock (_sales)
        {
            return _sales.Sum();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void CloseDay()
    {
        lock (_sales)
        {
            SaveAsync().GetAwaiter().GetResult();
            _sales.Clear();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task SaveAsync()
    {
        await Task.Run(() => write(this)).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.GetTempFileName(), "saved").ConfigureAwait(false);
    }
}

/// <summary>The paper in stock. Counting it gives up when it takes too long.</summary>
internal sealed class PaperStock
{
    private readonly Dictionary<string, int> _sheets = new() { ["A3"] = 4_000, ["A4"] = 20_000 };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Sheets(string size)
    {
        lock (_sheets)
        {
            return _sheets[size];
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool Count(Func<Task> count)
    {
        lock (_sheets)
        {
            return count().Wait(TimeSpan.FromMinutes(30));
        }
    }
}
