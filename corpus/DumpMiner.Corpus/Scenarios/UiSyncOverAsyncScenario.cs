// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Desktop;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// A UI thread blocks on a task. In a deadlock, the task's continuation is queued to that same thread, so neither can
/// go on; otherwise the thread only hangs until the task completes.
/// </summary>
internal sealed class UiSyncOverAsyncScenario(
    string name,
    string title,
    string description,
    UiFramework framework,
    Func<Task<decimal[]>, Task, decimal> refresh,
    bool deadlock,
    string blockingMethod,
    string awaitingMethod,
    string synchronizationContext) : Scenario
{
    private readonly UiFramework _framework = framework;
    private readonly Func<Task<decimal[]>, Task, decimal> _refresh = refresh;
    private readonly bool _deadlock = deadlock;
    private readonly string _blockingMethod = blockingMethod;
    private readonly string _awaitingMethod = awaitingMethod;
    private readonly string _synchronizationContext = synchronizationContext;

    public static UiSyncOverAsyncScenario WindowsForms { get; } = new(
        "winforms-sync-over-async",
        "UI thread deadlocked on Task.Wait() (Windows Forms)",
        "The Windows Forms UI thread runs OrderScreen.RefreshTotal, which calls OrderService.LoadTotalAsync(...).Wait(). " +
        "LoadTotalAsync awaits the order lines on the UI thread's synchronization context, so when the lines arrive its " +
        "continuation is posted to the UI thread, which is blocked until LoadTotalAsync completes. Neither can go on.",
        UiFramework.WindowsForms,
        OrderScreen.RefreshTotal,
        deadlock: true,
        "DumpMiner.Corpus.Scenarios.Desktop.OrderScreen.RefreshTotal",
        "DumpMiner.Corpus.Scenarios.Desktop.OrderService.LoadTotalAsync",
        "System.Windows.Forms.WindowsFormsSynchronizationContext");

    public static UiSyncOverAsyncScenario Wpf { get; } = new(
        "wpf-sync-over-async",
        "UI thread deadlocked on GetAwaiter().GetResult() (WPF)",
        "The WPF dispatcher thread runs PortfolioView.RefreshPrices, which blocks on " +
        "PriceFeed.GetBestPriceAsync(...).GetAwaiter().GetResult(). GetBestPriceAsync starts with await Task.Yield(), " +
        "which queues its continuation to the dispatcher's synchronization context, whose thread is the one that " +
        "waits. Neither can go on.",
        UiFramework.Wpf,
        PortfolioView.RefreshPrices,
        deadlock: true,
        "DumpMiner.Corpus.Scenarios.Desktop.PortfolioView.RefreshPrices",
        "DumpMiner.Corpus.Scenarios.Desktop.PriceFeed.GetBestPriceAsync",
        "System.Windows.Threading.DispatcherSynchronizationContext");

    public static UiSyncOverAsyncScenario WindowsFormsHang { get; } = new(
        "winforms-blocked-on-task",
        "UI thread blocked on Task.Result for data that never arrives (Windows Forms)",
        "The Windows Forms UI thread runs InvoiceScreen.RefreshBalance, which reads " +
        "InvoiceService.LoadBalanceAsync(...).Result. LoadBalanceAsync awaits the invoice entries with " +
        "ConfigureAwait(false), so it does not need the UI thread, but the entries never arrive. Two callbacks queued to " +
        "the UI thread, the continuation of ShowStatusAsync and one the screen posts itself, refer to the balance but " +
        "do not complete it. The UI thread hangs; it is not a deadlock.",
        UiFramework.WindowsForms,
        InvoiceScreen.RefreshBalance,
        deadlock: false,
        "DumpMiner.Corpus.Scenarios.Desktop.InvoiceScreen.RefreshBalance",
        "DumpMiner.Corpus.Scenarios.Desktop.InvoiceService.LoadBalanceAsync",
        "System.Windows.Forms.WindowsFormsSynchronizationContext");

    public override string Name { get; } = name;

    public override string Title { get; } = title;

    public override string Description { get; } = description;

    public override string Problem => "sync-over-async";

    public override bool NeedsDesktop => true;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        new(Problem, [
            Subject.Method(facts["blockingMethod"]!.GetValue<string>()),
            Subject.Thread(facts["uiThread"]!["managedThreadId"]!.GetValue<int>())]),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var ui = UiThread.Block(_framework, _refresh, deliverData: _deadlock);
        return new JsonObject
        {
            ["blockingMethod"] = _blockingMethod,
            ["awaitingMethod"] = _awaitingMethod,
            ["synchronizationContext"] = _synchronizationContext,
            ["uiThread"] = new JsonObject { ["managedThreadId"] = ui.ManagedThreadId },
            ["continuationQueued"] = _deadlock,
        };
    }
}
