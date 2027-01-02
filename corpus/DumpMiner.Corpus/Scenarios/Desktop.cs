// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.CompilerServices;
#if WINDOWS || NETFRAMEWORK
using System.Windows.Forms;
using System.Windows.Threading;
#endif

namespace DumpMiner.Corpus.Scenarios.Desktop;

/// <summary>The UI framework whose thread runs a screen.</summary>
internal enum UiFramework
{
    WindowsForms,
    Wpf,
}

/// <summary>The synchronization context a UI thread runs with.</summary>
internal enum UiContext
{
    /// <summary>The one its framework installs.</summary>
    Framework,

    /// <summary>The application's own, which forwards to the one Windows Forms installs.</summary>
    Application,

    /// <summary>None: Windows Forms is told not to install one, and the message loop runs what a control is asked to invoke.</summary>
    None,
}

internal static class OrderService
{
    /// <summary>Awaits on the caller's synchronization context, as UI code usually does.</summary>
    public static async Task<decimal> LoadTotalAsync(Task<decimal[]> lines) => (await lines).Sum();
}

internal static class OrderScreen
{
    // Unoptimized, so that the JIT keeps Task.Wait() as a frame of its own instead of inlining it here.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    public static decimal RefreshTotal(Task<decimal[]> lines, Task refreshed)
    {
        var total = OrderService.LoadTotalAsync(lines);
        Screen.BlockingOn = total;

        // The defect: the UI thread blocks on work whose continuation needs the UI thread.
        total.Wait();
        return total.Result;
    }
}

internal static class PriceFeed
{
    /// <summary>Yields first, which queues its continuation to the caller's synchronization context at once.</summary>
    public static async Task<decimal> GetBestPriceAsync(Task<decimal[]> quotes)
    {
        await Task.Yield();
        return (await quotes).Min();
    }
}

internal static class PortfolioView
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal RefreshPrices(Task<decimal[]> quotes, Task refreshed)
    {
        // Queued ahead of the continuation, so the dispatcher's queue must be followed past its first item.
        SynchronizationContext.Current!.Post(static _ => { }, null);
        var bestPrice = PriceFeed.GetBestPriceAsync(quotes);
        Screen.BlockingOn = bestPrice;

        // The same defect, through GetAwaiter().GetResult().
        return bestPrice.GetAwaiter().GetResult();
    }
}

internal static class InvoiceService
{
    /// <summary>Does not need the caller's synchronization context to finish.</summary>
    public static async Task<decimal> LoadBalanceAsync(Task<decimal[]> entries) => (await entries.ConfigureAwait(false)).Sum();
}

internal static class InvoiceScreen
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal RefreshBalance(Task<decimal[]> entries, Task refreshed)
    {
        var balance = InvoiceService.LoadBalanceAsync(entries);

        // Two callbacks queued to the UI thread refer to the balance without completing it: the continuation of
        // ShowStatusAsync, and one the screen posts itself.
        _ = ShowStatusAsync(balance, refreshed);
        SynchronizationContext.Current!.Post(static state => Console.Error.WriteLine(((Task)state!).Status), balance);
        Screen.BlockingOn = balance;

        // The UI thread hangs until the entries arrive, but nothing it would run is needed to get them.
        return balance.Result;
    }

    private static async Task ShowStatusAsync(Task<decimal> balance, Task refreshed)
    {
        await refreshed;
        Console.Error.WriteLine(balance.IsCompleted ? "balance ready" : "balance pending");
    }
}

internal static class ImportService
{
    public static async Task<decimal> SaveRowsAsync(Task<decimal[]> rows) => (await rows).Sum();
}

internal static class ImportScreen
{
    // More updates than DumpMiner reads from a queue.
    public const int ProgressUpdates = 1100;

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    public static decimal ImportRows(Task<decimal[]> rows, Task refreshed)
    {
        // The UI thread imports on its own, so the progress updates it reports queue up until it returns to its
        // message loop, ahead of the continuation of SaveRowsAsync.
        IProgress<int> progress = new Progress<int>(static _ => { });
        for (int row = 1; row <= ProgressUpdates; row++)
        {
            progress.Report(row);
        }

        var saved = ImportService.SaveRowsAsync(rows);
        Screen.BlockingOn = saved;
        saved.Wait();
        return saved.Result;
    }
}

internal static class StatementService
{
    public static async Task<decimal> LoadBalanceAsync(Task<decimal[]> entries) => (await entries).Sum();

    public static async Task<decimal> LoadFeesAsync(Task<decimal[]> entries) => (await entries.ConfigureAwait(false)).Length * 0.5m;
}

internal static class StatementScreen
{
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    public static decimal RefreshStatement(Task<decimal[]> entries, Task refreshed)
    {
        var balance = StatementService.LoadBalanceAsync(entries);
        var fees = StatementService.LoadFeesAsync(entries);
        Screen.BlockingOn = balance;
        Task.WaitAll(balance, fees);
        return balance.Result - fees.Result;
    }
}

internal static class QuoteService
{
    public static async Task<decimal> GetQuoteAsync(Task<decimal[]> quotes) => (await quotes).Max();
}

internal static class QuoteBoard
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal RefreshQuote(Task<decimal[]> quotes, Task refreshed)
    {
        var quote = QuoteService.GetQuoteAsync(quotes);

        // The board gives up on the quote after ten minutes, so the dispatcher thread waits for the quote or the delay.
        using var timeout = new CancellationTokenSource();
        var first = Task.WhenAny(quote, Task.Delay(TimeSpan.FromMinutes(10), timeout.Token));
        Screen.BlockingOn = first;
        bool quoted = first.Result == quote;
        timeout.Cancel();
        return quoted ? quote.Result : 0m;
    }
}

internal static class QuoteScreen
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal RefreshQuote(Task<decimal[]> quotes, Task refreshed)
    {
        var quote = QuoteService.GetQuoteAsync(quotes);
        Screen.BlockingOn = quote;
        return quote.Result;
    }
}

internal static class Screen
{
    private static Task? s_blockingOn;

    /// <summary>The task a screen is about to block on, set once the task exists and its continuation is registered.</summary>
    public static Task? BlockingOn
    {
        get => Volatile.Read(ref s_blockingOn);
        set => Volatile.Write(ref s_blockingOn, value);
    }
}

internal static class UiThread
{
    /// <summary>
    /// Starts a UI thread that runs <paramref name="refresh"/> from its message loop and waits until it blocks. Then
    /// queues two callbacks to its synchronization context, if it has one, which it never runs, completes the task that
    /// tells the screen it was refreshed, and when <paramref name="deliverData"/> is set, completes the data the
    /// awaiting method waits for. Each completion queues the continuations awaiting on the UI thread's context behind
    /// the callbacks.
    /// </summary>
    public static Thread Block(UiFramework framework, UiContext kind, Func<Task<decimal[]>, Task, decimal> refresh, bool deliverData)
    {
#if WINDOWS || NETFRAMEWORK
        if (framework == UiFramework.Wpf && kind != UiContext.Framework)
        {
            // Every dispatcher frame installs WPF's own context, whatever the thread had.
            throw new ArgumentException("A WPF UI thread runs only with the context WPF installs.", nameof(kind));
        }

        var data = new TaskCompletionSource<decimal[]>();
        var refreshed = new TaskCompletionSource<bool>();
        SynchronizationContext? context = null;
        var thread = Start(framework, kind, installed => context = installed, () => refresh(data.Task, refreshed.Task));

        // Task.Wait spins before it registers its waiter on the task and blocks.
        ScenarioContext.WaitUntil(() => Screen.BlockingOn is { } task && HasSynchronousWaiter(task) && Waits(thread), "the UI thread blocks");
        context?.Post(static _ => { }, null);
        context?.Post(static _ => { }, null);

        // Completing a source runs its continuations here, and posting one to the context is all that takes.
        refreshed.SetResult(true);
        if (deliverData)
        {
            data.SetResult([19.99m, 5.25m, 120m]);
        }

        return thread;
#else
        _ = kind;
        _ = refresh;
        _ = deliverData;
        throw new PlatformNotSupportedException($"A {framework} UI thread needs a build for Windows.");
#endif
    }

    /// <summary>Starts a UI thread, waits until its message loop has run <paramref name="body"/>, and leaves the loop running.</summary>
    public static void Run(UiFramework framework, Action body)
    {
#if WINDOWS || NETFRAMEWORK
        using var ran = new ManualResetEventSlim();
        Start(framework, UiContext.Framework, static _ => { }, () =>
        {
            body();
            ran.Set();
        });
        ran.Wait();
#else
        _ = body;
        throw new PlatformNotSupportedException($"A {framework} UI thread needs a build for Windows.");
#endif
    }

#if WINDOWS || NETFRAMEWORK
    private static Thread Start(UiFramework framework, UiContext kind, Action<SynchronizationContext?> installed, Action body)
    {
        var thread = new Thread(() =>
        {
            if (framework == UiFramework.WindowsForms && kind == UiContext.None)
            {
                WindowsFormsSynchronizationContext.AutoInstall = false;
                var control = new Control();
                _ = control.Handle;
                installed(null);
                control.BeginInvoke(body);
                Application.Run();
            }
            else if (framework == UiFramework.WindowsForms)
            {
                SynchronizationContext context = new WindowsFormsSynchronizationContext();
                if (kind == UiContext.Application)
                {
                    context = new TelemetrySynchronizationContext(context);
                }

                SynchronizationContext.SetSynchronizationContext(context);
                installed(context);
                context.Post(_ => body(), null);
                Application.Run();
            }
            else
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                var context = new DispatcherSynchronizationContext(dispatcher);
                SynchronizationContext.SetSynchronizationContext(context);
                installed(context);
                dispatcher.BeginInvoke(body);
                Dispatcher.Run();
            }
        })
        {
            Name = "UI",
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread;
    }

    private static bool Waits(Thread thread) => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0;

    /// <summary>
    /// Whether Task.Wait has registered its waiter among the task's continuations. The task library does not expose
    /// them, so they are read from its private field, which .NET and .NET Framework share.
    /// </summary>
    private static bool HasSynchronousWaiter(Task task)
    {
        object? continuation = typeof(Task).GetField("m_continuationObject", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(task);
        if (continuation is List<object?> continuations)
        {
            lock (continuations)
            {
                return continuations.Exists(IsSynchronousWaiter);
            }
        }

        return IsSynchronousWaiter(continuation);

        // Task.Wait registers a SetOnInvokeMres, Task.WaitAll a SetOnCountdownMres.
        static bool IsSynchronousWaiter(object? item) => item?.GetType().Name is "SetOnInvokeMres" or "SetOnCountdownMres";
    }
#endif
}

#if WINDOWS || NETFRAMEWORK
/// <summary>
/// An application's synchronization context for its UI thread, which forwards callbacks to the context Windows Forms
/// installs, as one that counts or logs them does.
/// </summary>
internal sealed class TelemetrySynchronizationContext(SynchronizationContext inner) : SynchronizationContext
{
    private readonly SynchronizationContext _inner = inner;

    public override void Post(SendOrPostCallback d, object? state) => _inner.Post(d, state);

    public override void Send(SendOrPostCallback d, object? state) => _inner.Send(d, state);

    public override SynchronizationContext CreateCopy() => this;
}
#endif
