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
        Screen.Blocking = true;

        // The defect: the UI thread blocks on work whose continuation needs the UI thread.
        return OrderService.LoadTotalAsync(lines).Result;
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
        Screen.Blocking = true;

        // The same defect, through GetAwaiter().GetResult().
        return PriceFeed.GetBestPriceAsync(quotes).GetAwaiter().GetResult();
    }
}

internal static class Screen
{
    private static volatile bool s_blocking;

    public static bool Blocking
    {
        get => s_blocking;
        set => s_blocking = value;
    }
}

internal static class UiThread
{
    /// <summary>
    /// Starts a UI thread that runs <paramref name="refresh"/> from its message loop, waits until it blocks, then
    /// completes the data it waits for, which posts the awaiting method's continuation to that blocked thread.
    /// </summary>
    public static Thread BlockWithQueuedContinuation(UiFramework framework, Func<Task<decimal[]>, decimal> refresh)
    {
#if WINDOWS || NETFRAMEWORK
        var data = new TaskCompletionSource<decimal[]>();
        var thread = Start(framework, () => refresh(data.Task));
        ScenarioContext.WaitUntil(() => Screen.Blocking && Waits(thread), "the UI thread blocks");
        data.SetResult([19.99m, 5.25m, 120m]);
        ScenarioContext.WaitUntil(() => Waits(thread), "the UI thread still blocks");
        return thread;
#else
        _ = refresh;
        throw new PlatformNotSupportedException($"A {framework} UI thread needs a build for Windows.");
#endif
    }

#if WINDOWS || NETFRAMEWORK
    private static Thread Start(UiFramework framework, Action body)
    {
        var thread = new Thread(() =>
        {
            if (framework == UiFramework.WindowsForms)
            {
                var context = new WindowsFormsSynchronizationContext();
                SynchronizationContext.SetSynchronizationContext(context);
                context.Post(_ => body(), null);
                Application.Run();
            }
            else
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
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
