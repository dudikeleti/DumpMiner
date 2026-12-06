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
    /// queues two callbacks to its synchronization context, which it never runs, completes the task that tells the
    /// screen it was refreshed, and when <paramref name="deliverData"/> is set, completes the data the awaiting method
    /// waits for. Each completion queues the continuations awaiting on the UI thread's context behind the callbacks.
    /// </summary>
    public static Thread Block(UiFramework framework, Func<Task<decimal[]>, Task, decimal> refresh, bool deliverData)
    {
#if WINDOWS || NETFRAMEWORK
        var data = new TaskCompletionSource<decimal[]>();
        var refreshed = new TaskCompletionSource<bool>();
        SynchronizationContext? context = null;
        var thread = Start(framework, installed => context = installed, () => refresh(data.Task, refreshed.Task));

        // Task.Wait spins before it registers its waiter on the task and blocks.
        ScenarioContext.WaitUntil(() => Screen.BlockingOn is { } task && HasSynchronousWaiter(task) && Waits(thread), "the UI thread blocks");
        context!.Post(static _ => { }, null);
        context.Post(static _ => { }, null);

        // Completing a source runs its continuations here, and posting one to the context is all that takes.
        refreshed.SetResult(true);
        if (deliverData)
        {
            data.SetResult([19.99m, 5.25m, 120m]);
        }

        return thread;
#else
        _ = refresh;
        _ = deliverData;
        throw new PlatformNotSupportedException($"A {framework} UI thread needs a build for Windows.");
#endif
    }

#if WINDOWS || NETFRAMEWORK
    private static Thread Start(UiFramework framework, Action<SynchronizationContext> installed, Action body)
    {
        var thread = new Thread(() =>
        {
            if (framework == UiFramework.WindowsForms)
            {
                var context = new WindowsFormsSynchronizationContext();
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

        static bool IsSynchronousWaiter(object? item) => item?.GetType().Name == "SetOnInvokeMres";
    }
#endif
}
