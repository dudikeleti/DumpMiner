// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Desktop;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// A UI thread blocks on a task. In a deadlock, the task's continuation is queued to that same thread, so neither can
/// go on; otherwise the thread only hangs until the task completes.
/// </summary>
/// <param name="name">The scenario's name.</param>
/// <param name="title">The scenario's title.</param>
/// <param name="description">What the process does.</param>
/// <param name="framework">The UI framework.</param>
/// <param name="refresh">What the UI thread runs, which blocks.</param>
/// <param name="continuationQueued">Whether the task's continuation is queued to the UI thread.</param>
/// <param name="blockingMethod">The method that blocks.</param>
/// <param name="awaitingMethod">The async method whose task it blocks on.</param>
/// <param name="synchronizationContext">The type of the UI thread's synchronization context; null when it has none.</param>
/// <param name="uiContext">The synchronization context the UI thread runs with.</param>
/// <param name="waiterType">The waiter the blocking call registers on the task.</param>
/// <param name="waitCanEndOtherwise">Whether a timeout ends the wait whatever the task does.</param>
/// <param name="deadlockNotChecked">
/// Why DumpMiner cannot check whether the UI thread is deadlocked, as the <c>reasonCode</c> of the report; null when it can.
/// </param>
/// <param name="queuedAhead">How many callbacks the UI thread queues to itself before it blocks.</param>
internal sealed class UiSyncOverAsyncScenario(
    string name,
    string title,
    string description,
    UiFramework framework,
    Func<Task<decimal[]>, Task, decimal> refresh,
    bool continuationQueued,
    string blockingMethod,
    string awaitingMethod,
    string? synchronizationContext,
    UiContext uiContext = UiContext.Framework,
    string waiterType = UiSyncOverAsyncScenario.TaskWaiter,
    bool waitCanEndOtherwise = false,
    string? deadlockNotChecked = null,
    int queuedAhead = 0) : Scenario
{
    private const string TaskWaiter = "System.Threading.Tasks.Task+SetOnInvokeMres";
    private const string WindowsFormsContext = "System.Windows.Forms.WindowsFormsSynchronizationContext";
    private const string WpfContext = "System.Windows.Threading.DispatcherSynchronizationContext";
    private const string DesktopTypes = "DumpMiner.Corpus.Scenarios.Desktop.";

    private readonly UiFramework _framework = framework;
    private readonly UiContext _uiContext = uiContext;
    private readonly Func<Task<decimal[]>, Task, decimal> _refresh = refresh;
    private readonly bool _continuationQueued = continuationQueued;
    private readonly string _blockingMethod = blockingMethod;
    private readonly string _awaitingMethod = awaitingMethod;
    private readonly string? _synchronizationContext = synchronizationContext;
    private readonly string _waiterType = waiterType;
    private readonly bool _waitCanEndOtherwise = waitCanEndOtherwise;
    private readonly string? _deadlockNotChecked = deadlockNotChecked;
    private readonly int _queuedAhead = queuedAhead;

    public static UiSyncOverAsyncScenario WindowsForms { get; } = new(
        "winforms-sync-over-async",
        "UI thread deadlocked on Task.Wait() (Windows Forms)",
        "The Windows Forms UI thread runs OrderScreen.RefreshTotal, which calls OrderService.LoadTotalAsync(...).Wait(). " +
        "LoadTotalAsync awaits the order lines on the UI thread's synchronization context, so when the lines arrive its " +
        "continuation is posted to the UI thread, which is blocked until LoadTotalAsync completes. Neither can go on.",
        UiFramework.WindowsForms,
        OrderScreen.RefreshTotal,
        continuationQueued: true,
        DesktopTypes + "OrderScreen.RefreshTotal",
        DesktopTypes + "OrderService.LoadTotalAsync",
        WindowsFormsContext);

    public static UiSyncOverAsyncScenario Wpf { get; } = new(
        "wpf-sync-over-async",
        "UI thread deadlocked on GetAwaiter().GetResult() (WPF)",
        "The WPF dispatcher thread runs PortfolioView.RefreshPrices, which blocks on " +
        "PriceFeed.GetBestPriceAsync(...).GetAwaiter().GetResult(). GetBestPriceAsync starts with await Task.Yield(), " +
        "which queues its continuation to the dispatcher's synchronization context, whose thread is the one that " +
        "waits. Neither can go on.",
        UiFramework.Wpf,
        PortfolioView.RefreshPrices,
        continuationQueued: true,
        DesktopTypes + "PortfolioView.RefreshPrices",
        DesktopTypes + "PriceFeed.GetBestPriceAsync",
        WpfContext);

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
        continuationQueued: false,
        DesktopTypes + "InvoiceScreen.RefreshBalance",
        DesktopTypes + "InvoiceService.LoadBalanceAsync",
        WindowsFormsContext);

    public static UiSyncOverAsyncScenario ApplicationContext { get; } = new(
        "winforms-application-context",
        "UI thread deadlocked under the application's own synchronization context (Windows Forms)",
        "The Windows Forms UI thread runs with TelemetrySynchronizationContext, the application's own context, which " +
        "forwards every callback to the context Windows Forms installs. The thread runs OrderScreen.RefreshTotal, which " +
        "calls OrderService.LoadTotalAsync(...).Wait(). LoadTotalAsync awaits the order lines on that context, so when " +
        "the lines arrive its continuation is queued to the UI thread, which is blocked until LoadTotalAsync completes. " +
        "Neither can go on. DumpMiner does not read the queue of an application's context, so it cannot tell.",
        UiFramework.WindowsForms,
        OrderScreen.RefreshTotal,
        continuationQueued: true,
        DesktopTypes + "OrderScreen.RefreshTotal",
        DesktopTypes + "OrderService.LoadTotalAsync",
        DesktopTypes + "TelemetrySynchronizationContext",
        UiContext.Application,
        deadlockNotChecked: "unsupported-synchronization-context");

    public static UiSyncOverAsyncScenario FloodedQueue { get; } = new(
        "winforms-flooded-queue",
        "UI thread deadlocked behind a flood of progress updates (Windows Forms)",
        $"The Windows Forms UI thread runs ImportScreen.ImportRows, which reports its progress {ImportScreen.ProgressUpdates} " +
        "times through Progress<int>. Each report queues a callback to the UI thread, which does not return to its " +
        "message loop to run them. Then it calls ImportService.SaveRowsAsync(...).Wait(). SaveRowsAsync awaits the rows " +
        "on the UI thread's synchronization context, so when the rows arrive its continuation is queued behind the " +
        "progress updates, and neither can go on. The queue holds more callbacks than DumpMiner reads, so it cannot tell.",
        UiFramework.WindowsForms,
        ImportScreen.ImportRows,
        continuationQueued: true,
        DesktopTypes + "ImportScreen.ImportRows",
        DesktopTypes + "ImportService.SaveRowsAsync",
        WindowsFormsContext,
        deadlockNotChecked: "search-limit",
        queuedAhead: ImportScreen.ProgressUpdates);

    public static UiSyncOverAsyncScenario WaitAll { get; } = new(
        "winforms-wait-all",
        "UI thread deadlocked on Task.WaitAll (Windows Forms)",
        "The Windows Forms UI thread runs StatementScreen.RefreshStatement, which calls Task.WaitAll on " +
        "StatementService.LoadBalanceAsync and LoadFeesAsync. LoadBalanceAsync awaits the entries on the UI thread's " +
        "synchronization context, so when they arrive its continuation is queued to the UI thread, which is blocked " +
        "until both complete. Neither can go on. Task.WaitAll registers a waiter that DumpMiner does not read, so it " +
        "cannot tell.",
        UiFramework.WindowsForms,
        StatementScreen.RefreshStatement,
        continuationQueued: true,
        DesktopTypes + "StatementScreen.RefreshStatement",
        DesktopTypes + "StatementService.LoadBalanceAsync",
        WindowsFormsContext,
        waiterType: "System.Threading.Tasks.Task+SetOnCountdownMres",
        deadlockNotChecked: "waiter-not-on-stack");

    public static UiSyncOverAsyncScenario WaitWithTimeout { get; } = new(
        "wpf-wait-with-timeout",
        "UI thread blocked on Task.WhenAny with a timeout (WPF)",
        "The WPF dispatcher thread runs QuoteBoard.RefreshQuote, which reads the result of Task.WhenAny of " +
        "QuoteService.GetQuoteAsync and a ten-minute Task.Delay. GetQuoteAsync awaits the quotes on the dispatcher's " +
        "synchronization context, so when they arrive its continuation is queued to the dispatcher thread, which waits. " +
        "The thread stops responding, but the delay ends the wait: it is not a deadlock.",
        UiFramework.Wpf,
        QuoteBoard.RefreshQuote,
        continuationQueued: true,
        DesktopTypes + "QuoteBoard.RefreshQuote",
        DesktopTypes + "QuoteService.GetQuoteAsync",
        WpfContext,
        waitCanEndOtherwise: true);

    public static UiSyncOverAsyncScenario NoContext { get; } = new(
        "winforms-no-context",
        "UI thread without a synchronization context blocked on Task.Result (Windows Forms)",
        "Windows Forms is told not to install its synchronization context on the UI thread, which runs " +
        "QuoteScreen.RefreshQuote from a control's BeginInvoke. RefreshQuote reads QuoteService.GetQuoteAsync(...).Result, " +
        "and GetQuoteAsync awaits quotes that never arrive. Without a context, the await would resume on the thread " +
        "pool, so nothing is queued to the UI thread: it hangs, but it is not a deadlock.",
        UiFramework.WindowsForms,
        QuoteScreen.RefreshQuote,
        continuationQueued: false,
        DesktopTypes + "QuoteScreen.RefreshQuote",
        DesktopTypes + "QuoteService.GetQuoteAsync",
        synchronizationContext: null,
        UiContext.None);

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
        var ui = UiThread.Block(_framework, _uiContext, _refresh, deliverData: _continuationQueued);
        return new JsonObject
        {
            ["blockingMethod"] = _blockingMethod,
            ["awaitingMethod"] = _awaitingMethod,
            ["synchronizationContext"] = _synchronizationContext,
            ["uiThread"] = new JsonObject { ["managedThreadId"] = ui.ManagedThreadId },
            ["waiterType"] = _waiterType,
            ["queuedAhead"] = _queuedAhead,
            ["continuationQueued"] = _continuationQueued,
            ["waitCanEndOtherwise"] = _waitCanEndOtherwise,
            ["deadlockNotChecked"] = _deadlockNotChecked,
        };
    }
}
