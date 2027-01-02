// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Bakeries;

internal readonly record struct PriceChange(int Article, int Cents);

/// <summary>The price changes of a chain of bakeries.</summary>
internal sealed class PriceFeed : IDisposable
{
    private readonly Subject<PriceChange> _changes = new();

    public IObservable<PriceChange> Changes => _changes;

    public void Publish(PriceChange change) => _changes.OnNext(change);

    public void Dispose() => _changes.Dispose();
}

/// <summary>A panel on a shelf that shows the price of an article, and does so on a thread of the scheduler's.</summary>
internal sealed class PricePanel : IDisposable
{
    private readonly IDisposable _subscription;
    private readonly int _article;
    private volatile Thread? _thread;

    public PricePanel(PriceFeed feed, int article)
    {
        _article = article;
        _subscription = feed.Changes.ObserveOn(TaskPoolScheduler.Default).Subscribe(Show);
    }

    public int Cents { get; private set; }

    /// <summary>The thread that showed the last price.</summary>
    public Thread? Thread => _thread;

    public void Dispose() => _subscription.Dispose();

    private void Show(PriceChange change)
    {
        if (change.Article == _article)
        {
            Cents = change.Cents;
        }

        _thread = Thread.CurrentThread;
    }
}

/// <summary>A bakery with a thread for each till.</summary>
internal sealed class Bakery
{
    private readonly List<Till> _tills = [];
    private readonly ManualResetEvent _printerReady = new(false);

    public IReadOnlyList<Till> Tills => _tills;

    public void Open(int tills)
    {
        for (int i = 0; i < tills; i++)
        {
            var till = new Till(_printerReady);
            _tills.Add(till);
            till.Thread.Start();
        }
    }
}

internal sealed class Till
{
    private readonly AutoResetEvent _input = new(false);
    private readonly ManualResetEvent _printerReady;
    private volatile bool _receiptWanted;
    private volatile bool _printing;

    public Till(ManualResetEvent printerReady)
    {
        _printerReady = printerReady;
        Thread = new Thread(Serve, maxStackSize: 256 * 1024) { IsBackground = true, Name = "Till" };
    }

    public Thread Thread { get; }

    public bool IsPrinting => _printing;

    public void PrintReceipt()
    {
        _receiptWanted = true;
        _input.Set();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Serve()
    {
        while (true)
        {
            ReadArticle();
            if (_receiptWanted)
            {
                _receiptWanted = false;
                Print();
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReadArticle() => _input.WaitOne();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Print()
    {
        _printing = true;
        _printerReady.WaitOne();
        _printing = false;
    }
}
