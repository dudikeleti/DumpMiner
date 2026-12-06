// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal RefreshTotal(Task<decimal[]> lines)
    {
        var total = OrderService.LoadTotalAsync(lines);
        Screen.Blocking = true;

        // The defect: the UI thread blocks on work whose continuation needs the UI thread.
        return total.Result;
    }
}

internal static class PriceFeed
{
    public static async Task<decimal> GetBestPriceAsync(Task<decimal[]> quotes) => (await quotes).Min();
}

internal static class PortfolioView
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static decimal RefreshPrices(Task<decimal[]> quotes)
    {
        var bestPrice = PriceFeed.GetBestPriceAsync(quotes);
        Screen.Blocking = true;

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
    public static decimal RefreshBalance(Task<decimal[]> entries)
    {
        var balance = InvoiceService.LoadBalanceAsync(entries);
        Screen.Blocking = true;

        // The UI thread hangs until the entries arrive, but nothing it would run is needed to get them.
        return balance.Result;
    }
}

internal static class Screen
{
    private static volatile bool s_blocking;

    /// <summary>Set by a screen once the task it is about to block on exists, so its continuation is registered.</summary>
    public static bool Blocking
    {
        get => s_blocking;
        set => s_blocking = value;
    }
}

internal static class UiThread
{
    /// <summary>
    /// Starts a UI thread that runs <paramref name="refresh"/> from its message loop and waits until it blocks. Then
    /// queues two callbacks to its synchronization context, which it never runs, and when
    /// <paramref name="deliverData"/> is set, completes the data the awaiting method waits for, which queues that
    /// method's continuation behind them if it awaited on the UI thread's context.
    /// </summary>
    public static Thread Block(UiFramework framework, Func<Task<decimal[]>, decimal> refresh, bool deliverData)
    {
#if WINDOWS || NETFRAMEWORK
        var data = new TaskCompletionSource<decimal[]>();
        SynchronizationContext? context = null;
        var thread = Start(framework, installed => context = installed, () => refresh(data.Task));
        ScenarioContext.WaitUntil(() => Screen.Blocking && Waits(thread), "the UI thread blocks");
        context!.Post(static _ => { }, null);
        context.Post(static _ => { }, null);
        if (deliverData)
        {
            // Completing the source runs its continuations here, and posting one to the context is all that takes.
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
#endif
}
