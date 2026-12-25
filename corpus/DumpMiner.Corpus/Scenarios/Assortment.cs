// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;

namespace DumpMiner.Corpus.Scenarios.Assortment;

/// <summary>
/// The categories of a shop, each loaded once, when it is first asked for, and shared as a task. A category takes its
/// products from the one it derives from. The defect: nothing refuses two that derive from each other, so each one's load
/// awaits the other's.
/// </summary>
internal sealed class CategoryTree(IReadOnlyDictionary<string, string?> parents)
{
    /// <summary>The tree that the shop serves.</summary>
    public static CategoryTree? Current;

    private readonly ConcurrentDictionary<string, Lazy<Task<int>>> _loads = new(StringComparer.Ordinal);

    public Task<int> GetAsync(string name) => _loads.GetOrAdd(name, n => new Lazy<Task<int>>(() => LoadAsync(n))).Value;

    public async Task<string> DescribeAsync(string name) => $"{name}: {await GetAsync(name).ConfigureAwait(false)} products";

    private async Task<int> LoadAsync(string name)
    {
        await Task.Delay(10).ConfigureAwait(false);
        return parents[name] is { } parent ? await GetAsync(parent).ConfigureAwait(false) / 2 : 400;
    }
}

/// <summary>
/// Reads stock levels until it is stopped. The defect: the loop stops itself when the source says that it is at its end,
/// and stopping waits for the loop.
/// </summary>
internal sealed class StockFeed
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _loop = Task.CompletedTask;
    private volatile bool _stopping;

    public Task Start()
    {
        _loop = ReadAsync();
        _started.SetResult();
        return _loop;
    }

    public async Task StopAsync()
    {
        _stopping = true;
        await _loop.ConfigureAwait(false);
    }

    private async Task ReadAsync()
    {
        await _started.Task.ConfigureAwait(false);
        for (int level = 3; !_stopping; level--)
        {
            if (level == 0)
            {
                await StopAsync().ConfigureAwait(false);
            }
        }
    }
}

/// <summary>
/// Draws the images of a product. The defect: a drawing waits for all that the product has under way, and is one of them
/// itself.
/// </summary>
internal sealed class ProductImages
{
    private readonly List<Task> _underWay = [];
    private readonly TaskCompletionSource _listed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Draw()
    {
        Task drawing = DrawAsync();
        _underWay.Add(Task.CompletedTask);
        _underWay.Add(drawing);
        _listed.SetResult();
        return drawing;
    }

    private async Task DrawAsync()
    {
        await _listed.Task.ConfigureAwait(false);
        await Task.WhenAll(_underWay).ConfigureAwait(false);
    }
}

/// <summary>
/// Prices a bundle: the bundle waits for the price of each part, and tells who asks for it once it has them. The defect:
/// one part is priced as a share of the whole bundle.
/// </summary>
internal sealed class Bundle
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task<decimal> _price = Task.FromResult(0m);

    public Task<decimal> Price(int parts, out Task<string> label)
    {
        // Only the call that prices the bundle knows this source.
        var printed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        label = LabelAsync(printed.Task);
        _price = PriceAsync(parts, printed);
        _started.SetResult();
        return _price;
    }

    private static async Task<string> LabelAsync(Task<string> printed) => $"[{await printed.ConfigureAwait(false)}]";

    private async Task<decimal> PriceAsync(int parts, TaskCompletionSource<string> printed)
    {
        await _started.Task.ConfigureAwait(false);
        decimal[] prices = await Task.WhenAll(Enumerable.Range(0, parts).Select(PriceOfPartAsync)).ConfigureAwait(false);
        printed.SetResult($"{prices.Sum()}");
        return prices.Sum();
    }

    private async Task<decimal> PriceOfPartAsync(int part) => part == 0 ? await _price.ConfigureAwait(false) / 10 : part;
}

/// <summary>
/// Two sides of a handover that await each other, but each for a limited time, so both go on: the trap.
/// </summary>
internal sealed class Handover(TimeSpan limit)
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _closes = Task.Delay(limit);
    public static readonly System.Diagnostics.Stopwatch Watch = System.Diagnostics.Stopwatch.StartNew();
    public static readonly ConcurrentQueue<string> Log = new();
    private readonly bool _short = limit < TimeSpan.FromSeconds(1);

    public void Say(string what)
    {
        if (_short)
        {
            Log.Enqueue($"{Watch.Elapsed.TotalMilliseconds:F1} {what}");
        }
    }
    private Task _given = Task.CompletedTask;
    private Task _taken = Task.CompletedTask;

    public Task[] Start()
    {
        Say("start");
        _closes.ContinueWith(_ => Say("delay-over"), TaskContinuationOptions.ExecuteSynchronously);
        _given = GiveAsync();
        _taken = TakeAsync();
        _started.SetResult();
        return [_given, _taken];
    }

    private async Task GiveAsync()
    {
        await _started.Task.ConfigureAwait(false);
        Say("give-started");
        // The other side goes on at the limit. A busy machine can be late to see that, so this side gives it an hour more.
        await _taken.WaitAsync(limit + TimeSpan.FromHours(1)).ConfigureAwait(false);
        Say("give-over");
    }

    private async Task TakeAsync()
    {
        await _started.Task.ConfigureAwait(false);
        Say("take-started");
        await Task.WhenAny(_given, _closes).ConfigureAwait(false);
        Say("take-over");
    }
}

/// <summary>
/// A delivery round whose stops all wait for the van, and whose report waits for all the stops: many calls that share what
/// they wait for, and no circle, since the van comes.
/// </summary>
internal static class DeliveryRound
{
    public static async Task ReportAsync(int stops, TimeSpan vanComes)
    {
        Task van = LoadVanAsync(vanComes);
        await Task.WhenAll([van, .. Enumerable.Range(0, stops).Select(_ => DeliverAsync(van))]).ConfigureAwait(false);
    }

    private static async Task LoadVanAsync(TimeSpan comes) => await Task.Delay(comes).ConfigureAwait(false);

    private static async Task DeliverAsync(Task van) => await van.ConfigureAwait(false);
}
