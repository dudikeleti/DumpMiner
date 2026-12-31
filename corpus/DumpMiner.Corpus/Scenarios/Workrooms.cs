// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace DumpMiner.Corpus.Scenarios.Workrooms;

/// <summary>
/// The defect: a log that saves readings in the background. The loop that reads the channel fails on a line that is no
/// number, and nothing looks at its task, so once the channel is full every meter waits to write.
/// </summary>
internal sealed class MeterLog
{
    private readonly Channel<string> _lines = Channel.CreateBounded<string>(8);
    private readonly Task _saving;
    private double _total;

    public MeterLog() => _saving = Task.Run(SaveAsync);

    public static MeterLog? Current { get; set; }

    public bool Failed => _saving.IsFaulted;

    public double Total => _total;

    public ValueTask WriteAsync(string line, CancellationToken stop) => _lines.Writer.WriteAsync(line, stop);

    private async Task SaveAsync()
    {
        await foreach (string line in _lines.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            _total += double.Parse(line, CultureInfo.InvariantCulture);
        }
    }
}

internal sealed class Meter(MeterLog log, int number)
{
    public async Task ReportAsync(CancellationToken stop)
    {
        for (int reading = 0; ; reading++)
        {
            string line = number == 3 && reading == 5 ? "--.-" : (230 + (reading % 10)).ToString(CultureInfo.InvariantCulture);
            await log.WriteAsync(line, stop).ConfigureAwait(false);
        }
    }
}

/// <summary>A queue of its own over a channel, as programs wrap one.</summary>
internal sealed class SaleQueue
{
    private readonly Channel<int> _sales = Channel.CreateBounded<int>(4);

    public async Task EnqueueAsync(int sale, CancellationToken stop) => await _sales.Writer.WriteAsync(sale, stop).ConfigureAwait(false);

    public ValueTask<int> DequeueAsync(CancellationToken stop) => _sales.Reader.ReadAsync(stop);
}

/// <summary>The defect: the loop that files sales returns when its book is full, and the tills go on.</summary>
internal sealed class SalesBook(SaleQueue queue, int pages)
{
    private readonly List<int> _filed = [];
    private Task? _filing;

    public int Filed => _filed.Count;

    public void Open(CancellationToken stop) => _filing = FileAsync(stop);

    public Task CloseAsync() => _filing ?? Task.CompletedTask;

    /// <summary>A shop's day: it opens the book, and closes it when every till is done.</summary>
    public static async Task RunAsync(int tills, CancellationToken stop)
    {
        var queue = new SaleQueue();
        var book = new SalesBook(queue, pages: 3);
        book.Open(stop);
        await Task.WhenAll(Enumerable.Range(1, tills).Select(till => SellAsync(queue, till, stop))).ConfigureAwait(false);
        await book.CloseAsync().ConfigureAwait(false);
    }

    private async Task FileAsync(CancellationToken stop)
    {
        while (_filed.Count < pages)
        {
            _filed.Add(await queue.DequeueAsync(stop).ConfigureAwait(false));
        }
    }

    private static async Task SellAsync(SaleQueue queue, int till, CancellationToken stop)
    {
        for (int sale = 0; sale < 10; sale++)
        {
            await queue.EnqueueAsync((till * 100) + sale, stop).ConfigureAwait(false);
        }
    }
}

/// <summary>The defect: a preview reads the first rows of a file and leaves, while the call that reads the file goes on.</summary>
internal static class FilePreview
{
    public static async Task<int> FirstRowsAsync(int count, List<Task> reads, CancellationToken stop)
    {
        var rows = Channel.CreateBounded<string>(2);
        reads.Add(ReadFileAsync(rows.Writer, stop));
        int read = 0;
        await foreach (string row in rows.Reader.ReadAllAsync(stop).ConfigureAwait(false))
        {
            read += row.Length > 0 ? 1 : 0;
            if (read == count)
            {
                break;
            }
        }

        return read;
    }

    private static async Task ReadFileAsync(ChannelWriter<string> rows, CancellationToken stop)
    {
        for (int row = 0; await rows.WaitToWriteAsync(stop).ConfigureAwait(false); row++)
        {
            rows.TryWrite($"row {row}");
        }
    }
}

/// <summary>
/// Two channels in a row: pictures are scanned, resized and uploaded. The defect is an upload that fails: the resized
/// pictures fill their channel, the resizing waits, and the scanned ones fill theirs. With a slow upload nothing is wrong.
/// </summary>
internal sealed class PictureLine
{
    private readonly Channel<int> _scanned = Channel.CreateBounded<int>(3);
    private readonly Channel<int> _resized = Channel.CreateBounded<int>(3);
    private Task? _uploading;

    public static PictureLine? Current { get; set; }

    public bool Failed => _uploading?.IsFaulted == true;

    public Task[] Start(CancellationToken stop)
    {
        _uploading = UploadAsync(stop);
        return [ScanAsync(stop), ResizeAsync(stop)];
    }

    private async Task ScanAsync(CancellationToken stop)
    {
        for (int picture = 1; ; picture++)
        {
            await _scanned.Writer.WriteAsync(picture, stop).ConfigureAwait(false);
        }
    }

    private async Task ResizeAsync(CancellationToken stop)
    {
        await foreach (int picture in _scanned.Reader.ReadAllAsync(stop).ConfigureAwait(false))
        {
            await _resized.Writer.WriteAsync(picture * 2, stop).ConfigureAwait(false);
        }
    }

    private async Task UploadAsync(CancellationToken stop)
    {
        while (true)
        {
            int picture = await _resized.Reader.ReadAsync(stop).ConfigureAwait(false);
            if (picture > 4)
            {
                throw new IOException("The upload was refused.");
            }
        }
    }
}

/// <summary>The same two steps, whose last one is slow: it still reads both channels, one through the other.</summary>
internal sealed class ParcelLine(TimeSpan perParcel)
{
    private readonly Channel<int> _weighed = Channel.CreateBounded<int>(3);
    private readonly Channel<int> _labelled = Channel.CreateBounded<int>(3);

    public Task[] Start(CancellationToken stop) => [WeighAsync(stop), LabelAsync(stop), LoadAsync(stop)];

    private async Task WeighAsync(CancellationToken stop)
    {
        for (int parcel = 1; ; parcel++)
        {
            await _weighed.Writer.WriteAsync(parcel, stop).ConfigureAwait(false);
        }
    }

    private async Task LabelAsync(CancellationToken stop)
    {
        await foreach (int parcel in _weighed.Reader.ReadAllAsync(stop).ConfigureAwait(false))
        {
            await _labelled.Writer.WriteAsync(parcel, stop).ConfigureAwait(false);
        }
    }

    private async Task LoadAsync(CancellationToken stop)
    {
        await foreach (int parcel in _labelled.Reader.ReadAllAsync(stop).ConfigureAwait(false))
        {
            await Task.Delay(perParcel, stop).ConfigureAwait(false);
        }
    }
}

/// <summary>Orders in a static channel. The loop that ships them holds nothing of the channel while it ships one.</summary>
internal static class OrderDesk
{
    private static readonly Channel<int> s_orders = Channel.CreateBounded<int>(4);

    public static async Task PlaceAsync(int order, CancellationToken stop) => await s_orders.Writer.WriteAsync(order, stop).ConfigureAwait(false);

    public static async Task ShipAllAsync(TimeSpan perOrder, CancellationToken stop)
    {
        while (true)
        {
            int order = await NextAsync(stop).ConfigureAwait(false);
            await ShipAsync(order, perOrder, stop).ConfigureAwait(false);
        }
    }

    private static ValueTask<int> NextAsync(CancellationToken stop) => s_orders.Reader.ReadAsync(stop);

    private static async Task ShipAsync(int order, TimeSpan perOrder, CancellationToken stop) => await Task.Delay(perOrder + TimeSpan.FromMilliseconds(order % 10), stop).ConfigureAwait(false);
}

/// <summary>Print jobs in a static channel that nothing reads until a printer asks for the next one, as a request does.</summary>
internal static class PrintJobs
{
    private static readonly Channel<int> s_jobs = Channel.CreateBounded<int>(2);

    public static async Task SubmitAsync(int job, CancellationToken stop) => await s_jobs.Writer.WriteAsync(job, stop).ConfigureAwait(false);

    /// <summary>What a printer's request runs.</summary>
    public static bool TryTake(out int job) => s_jobs.Reader.TryRead(out job);
}

/// <summary>Labels that a thread of its own prints, one at a time.</summary>
internal sealed class LabelPrinter(TimeSpan perLabel)
{
    private readonly Channel<int> _labels = Channel.CreateBounded<int>(4);
    private volatile bool _isPrinting;

    /// <summary>Whether the thread took a label.</summary>
    public bool IsPrinting => _isPrinting;

    public async Task PrintAsync(int label, CancellationToken stop) => await _labels.Writer.WriteAsync(label, stop).ConfigureAwait(false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Work()
    {
        while (true)
        {
            if (_labels.Reader.TryRead(out _))
            {
                _isPrinting = true;
                Thread.Sleep(perLabel);
            }

            Thread.Sleep(10);
        }
    }
}

/// <summary>Counts that a timer takes out of the channel, some at a time.</summary>
internal sealed class HourlyCount : IDisposable
{
    private readonly Channel<int> _counts = Channel.CreateBounded<int>(4);
    private readonly System.Threading.Timer _timer;
    private long _sum;

    public HourlyCount(TimeSpan every) => _timer = new System.Threading.Timer(static count => ((HourlyCount)count!).Take(), this, every, every);

    public async Task AddAsync(int count, CancellationToken stop) => await _counts.Writer.WriteAsync(count, stop).ConfigureAwait(false);

    public void Dispose() => _timer.Dispose();

    private void Take()
    {
        while (_counts.Reader.TryRead(out int count))
        {
            _sum += count;
        }
    }
}

/// <summary>A channel used as a counter of free places: a visit writes to take one and reads to give it back.</summary>
internal sealed class ReadingRoom(int places)
{
    private readonly Channel<bool> _taken = Channel.CreateBounded<bool>(places);

    public async Task VisitAsync(TimeSpan stay, CancellationToken stop)
    {
        await _taken.Writer.WriteAsync(true, stop).ConfigureAwait(false);
        try
        {
            await Task.Delay(stay, stop).ConfigureAwait(false);
        }
        finally
        {
            _taken.Reader.TryRead(out _);
        }
    }
}
