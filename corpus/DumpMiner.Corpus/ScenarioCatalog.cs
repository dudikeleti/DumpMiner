// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

#if !NETFRAMEWORK && !WINDOWS
using System.Runtime.InteropServices;
#endif
using DumpMiner.Corpus.Scenarios;

namespace DumpMiner.Corpus;

/// <summary>Every scenario in the corpus.</summary>
internal static class ScenarioCatalog
{
    public static IReadOnlyList<Scenario> All { get; } =
#if NETFRAMEWORK
        // The .NET Framework build hosts only the scenarios whose code compiles there.
        [
            DeadlockScenario.TwoThreads, DeadlockScenario.ThreeThreads, LohFragmentationScenario.Fragmented, LohFragmentationScenario.Compacted,
            UiSyncOverAsyncScenario.WindowsForms, UiSyncOverAsyncScenario.Wpf, UiSyncOverAsyncScenario.WindowsFormsHang,
            UiSyncOverAsyncScenario.ApplicationContext, UiSyncOverAsyncScenario.FloodedQueue, UiSyncOverAsyncScenario.WaitAll,
            UiSyncOverAsyncScenario.WaitWithTimeout, UiSyncOverAsyncScenario.NoContext, new ObjectHeadersScenario(), new MemoryShapesScenario(),
            new TypeLayoutsScenario(), new StoredOrdersScenario(), new CollectionShapesScenario(), new HeldObjectsScenario(), new ClinicRecordsScenario(),
            new EventLeakShapesScenario(), new EventSubscribersInUseScenario(), new LoggedExceptionsScenario(),
            new GenericStaticCachesScenario(),
        ];
#else
    [
        new IdleScenario(),
        new UnhandledExceptionScenario(),
        new RethrownExceptionScenario(),
        new StaticConstructorCrashScenario(),
        new FailedTasksCrashScenario(),
        RaisedByRuntimeScenario.MissingLibrary,
        RaisedByRuntimeScenario.MissingLibraryForText,
        RaisedByRuntimeScenario.MissingLibraryInExpression,
        RaisedByRuntimeScenario.WrongCast,
        RaisedByRuntimeScenario.MissingAssembly,
        new ImportedOrderCrashScenario(),
        new TeaShopScenario(),
        new AsyncVoidCrashScenario(),
        FatalErrorScenario.StackOverflow,
        FatalErrorScenario.FailFast,
        FatalErrorScenario.NativeCrash,
        new DamagedReferenceScenario(),
        new DataRunAsCodeScenario(),
        new NullCallbackScenario(),
        CrashInCatchScenario.FailFast,
        CrashInCatchScenario.NativeCrash,
        DeadlockScenario.TwoThreads,
        DeadlockScenario.ThreeThreads,
#if NET9_0_OR_GREATER
        DeadlockScenario.ThreadingLock,
#endif
        new HostileNamesScenario(),
        SyncOverAsyncScenario.GetResult,
        SyncOverAsyncScenario.Result,
        OwnThreadsOnTasksScenario.AsyncCalls,
        OwnThreadsOnTasksScenario.WorkAndSignals,
        PoolStarvationScenario.Sleeping,
        PoolStarvationScenario.BlockingIo,
        PoolStarvationScenario.Mixed,
        new EventHandlerLeakScenario(),
        new EventHandlerLeakScenario(serverGC: true),
        new SingletonEventLeakScenario(),
        new EventLeakShapesScenario(),
        SubscriptionLeaksScenario.Callbacks,
        SubscriptionLeaksScenario.Lists,
        SubscriptionLeaksScenario.Libraries,
        FewSubscribersScenario.Leaked,
        BlockedFinalizerScenario.OnEvent,
        BlockedFinalizerScenario.AsleepForGood,
        new FinalizerLockWaitScenario(),
        FinalizerWaitsScenario.SocketClose,
        FinalizerWaitsScenario.NativeLock,
        FinalizerWaitsScenario.SocketAnswer,
        new LargeObjectCacheScenario(),
        new DictionaryCacheScenario(),
        LostKeysScenario.Lost,
        new JournalInMainScenario(),
        QueueBacklogScenario.WithoutLimit,
        GrowingStructuresScenario.Growing,
        NeedlessRetentionScenario.Needless,
        new BusyLockScenario(),
        new WriterLockScenario(),
        new NamedMutexScenario(),
        new MutexScenario(),
        new SemaphoreLockScenario(),
        LockAcrossTaskScenario.Deadlocked,
        LockAcrossTaskScenario.Slow,
        PrintShopScenario.Deadlocked,
        PrintShopScenario.InProgress,
        PrintShopScenario.DeadlockedInBindery,
        PrintShopScenario.SignalsInProgress,
        new ObjectHeadersScenario(),
        new MemoryShapesScenario(),
        new TypeLayoutsScenario(),
        new StoredOrdersScenario(),
        new CollectionShapesScenario(),
        new HeldObjectsScenario(),
        new ClinicRecordsScenario(),
        new RequestsInFlightScenario(),
        new BoundedCacheScenario(),
        new SlowFinalizerScenario(),
        FinalizerWaitsScenario.NativeSleep,
        FinalizerWaitsScenario.ShortCall,
        new HandledExceptionScenario(),
        new LoggedExceptionsScenario(),
        new ExceptionsBeingHandledScenario(),
        new AwaitingRequestsScenario(),
        new PoolConsumersScenario(),
        new SubscribedWidgetsScenario(),
        new EventSubscribersInUseScenario(),
        new SubscriptionsInUseScenario(),
        FewSubscribersScenario.InUse,
        LostKeysScenario.Matching,
        QueueBacklogScenario.WithLimit,
        GrowingStructuresScenario.Limited,
        NeedlessRetentionScenario.InUse,
        new ReplacedTablesScenario(),
        NeverEmptiedScenario.Growing,
        NeverEmptiedScenario.Emptied,
        new BatchInProgressScenario(),
        TaskFailuresScenario.Unobserved,
        TaskFailuresScenario.ObservedFailures,
        ExceptionStormScenario.Storm,
        ExceptionStormScenario.Logged,
        ExceptionStormScenario.Scattered,
        TimerLeakScenario.Leaked,
        TimerLeakScenario.LeakedThroughCallbacks,
        TimerLeakScenario.InUse,
        DroppedWorkScenario.TimeOuts,
        DroppedWorkScenario.Workers,
        DroppedWorkScenario.InUse,
        OutlivedTimersScenario.Running,
        OutlivedTimersScenario.Stopped,
        RepeatingWorkScenario.Timers,
        RepeatingWorkScenario.Loops,
        RepeatingWorkScenario.InUse,
        HttpClientScenario.PerRequest,
        HttpClientScenario.PlainHttp,
        HttpClientScenario.Shared,
        HttpClientsInTableScenario.Lost,
        HttpClientsInTableScenario.Matching,
        HttpClientsUsedOnceScenario.Once,
        HttpClientsUsedOnceScenario.Again,
        Http2ClientScenario.PerCall,
        Http2ClientScenario.InUse,
        AsyncHangScenario.Hung,
        AsyncHangScenario.Waiting,
        new AsyncGateScenario(),
        AsyncLockScenario.Leaked,
        AsyncLockScenario.Busy,
        AsyncFeedScenario.Dropped,
        AsyncFeedScenario.Live,
        StuckPipelineScenario.Stuck,
        StuckPipelineScenario.Slow,
        new AsyncMethodShapesScenario(),
        new AsyncComposedWaitsScenario(),
        new AsyncForwardedCallsScenario(),
        new AsyncCircleScenario(),
        new AsyncFullChannelsScenario(),
        OutsideWaitsScenario.HeldConnections,
        OutsideWaitsScenario.BusyConnections,
        OutsideWaitsScenario.UnreadOutput,
        OutsideWaitsScenario.ReadOutput,
        LohFragmentationScenario.Fragmented,
        LohFragmentationScenario.Compacted,
        LohFragmentationScenario.FewHoles,
        LohFragmentationScenario.MostlyLive,
        LohFragmentationScenario.OutOfMemory,
        new NativeMemoryLeakScenario(),
        MappedFilesScenario.Managed,
        MappedFilesScenario.Native,
        new ParkedThreadsScenario(),
        ManyThreadsScenario.OfALibrary,
        ManyThreadsScenario.InTwoWaits,
        new UndisposedSchedulersScenario(),
        new DedicatedWorkersScenario(),
        new EventWorkersScenario(),
        new SemaphoreWorkersScenario(),
        ManyPoolThreadsScenario.Blocked,
        ManyPoolThreadsScenario.Idle,
        new ThreadStaticCacheScenario(),
        new GenericStaticCachesScenario(),
        new InFlightWorkSetScenario(),
        new LiveCallsScenario(),
        new KeptPartsScenario(),
        DepartureBoardsScenario.Left,
        DepartureBoardsScenario.Read,
        WebRequestsScenario.SyncOverAsync,
        WebRequestsScenario.SlowDependency,
        OrderProgressScenario.Left,
        OrderProgressScenario.Followed,
        new DeadWorkerScenario(),
        new HostStartWaitScenario(),
        DbContextScenario.Captive,
        DbContextScenario.ImportInProgress,
        ContextsInUseScenario.Reused,
        ContextsInUseScenario.AtWork,
        MemoryCacheScenario.Unbounded,
        MemoryCacheScenario.Limited,
        RuntimeCacheScenario.Lasting,
        RuntimeCacheScenario.Expiring,
#if NET9_0_OR_GREATER
        new RepeatedAssembliesScenario(),
        new AssembliesInUseScenario(),
#endif
        HotLoopScenario.Endless,
        HotLoopScenario.InProgress,
        CalledByDelegateScenario.BusyWait,
        CalledByDelegateScenario.TimedQueries,
        new ClockPollingScenario(),
        RegexScenario.Backtracking,
        RegexScenario.BacktrackingCompiled,
        RegexScenario.Scan,
#if NET9_0_OR_GREATER
        new PasswordHashingScenario(),
#endif
        new ClosedConnectionScenario(),
        HashCollisionsScenario.StructKeys,
        HashCollisionsScenario.HashMethods,
        HashCollisionsScenario.LargeTables,
        new NativeWaitsScenario(),
        new FinalizerTouchedCacheScenario(),
        new DelegateKindsScenario(),
        new HotWaitsScenario(),
        ProfilerRewrittenIlScenario.Live,
        ProfilerRewrittenIlScenario.Crash,
        CrashProgramsScenario.Debug,
        CrashProgramsScenario.Release,
        CrashProgramsScenario.Optimized,
        CrashProgramsScenario.Hot,
        CrashShapesScenario.Debug,
        CrashShapesScenario.Release,
        CrashShapesScenario.Optimized,
        CrashShapesScenario.Hot,
        .. CrashShapesScenario.Moved,
        .. CrashProgramsScenario.Compared,
        .. CrashProgramsScenario.Usages,
        new LargeHeapScenario(),
        new LargeCacheScenario(),
        UiSyncOverAsyncScenario.WindowsForms,
        UiSyncOverAsyncScenario.Wpf,
        UiSyncOverAsyncScenario.WindowsFormsHang,
        UiSyncOverAsyncScenario.ApplicationContext,
        UiSyncOverAsyncScenario.FloodedQueue,
        UiSyncOverAsyncScenario.WaitAll,
        UiSyncOverAsyncScenario.WaitWithTimeout,
        UiSyncOverAsyncScenario.NoContext,
        new UiTimerLeakScenario(),
    ];
#endif

    /// <summary>
    /// The scenarios this build runs. The generator knows every scenario, but a build for Windows (<c>net11.0-windows</c>)
    /// runs only the ones that need a UI framework, and the other .NET builds run the rest: on macOS only those that run
    /// there, those that need the GNU C library only where it is, and those that load the corpus profiler only where the
    /// build compiled it. A build with runtime async (<c>net11.0-runtime-async</c>) runs only the ones with async methods.
    /// </summary>
    public static IEnumerable<Scenario> Hosted =>
#if NETFRAMEWORK
        All;
#elif RUNTIME_ASYNC
        BuildHosts.Where(s => s.HasAsyncMethods);
#else
        BuildHosts;
#endif

#if !NETFRAMEWORK
    private static IEnumerable<Scenario> BuildHosts =>
#if WINDOWS
        All.Where(s => s.NeedsDesktop);
#else
        All.Where(s => !s.NeedsDesktop && (s.RunsOnMacOS || !OperatingSystem.IsMacOS()) && (!s.NeedsGlibc || HasGlibc())
            && (!s.NeedsProfiler || Scenarios.Instrumentation.CorpusProfiler.IsBuilt));

    private static bool HasGlibc() =>
        OperatingSystem.IsLinux() && NativeLibrary.TryLoad("libc.so.6", out nint library) && NativeLibrary.TryGetExport(library, "gnu_get_libc_version", out _);
#endif
#endif

    public static Scenario? Find(string name) => All.Concat(OneByOne).FirstOrDefault(s => s.Name == name);

    /// <summary>
    /// The crash programs, each in a process of its own that it crashes. There are hundreds, so they are generated only
    /// when named, and the list has one line for all.
    /// </summary>
    private static IEnumerable<Scenario> OneByOne =>
#if NETFRAMEWORK || WINDOWS || RUNTIME_ASYNC
        [];
#else
        CrashProgramScenario.All;
#endif

    /// <summary>Writes one line per scenario: its name, then its title.</summary>
    public static int WriteList(TextWriter writer)
    {
        foreach (var scenario in All)
        {
            writer.WriteLine($"{scenario.Name,-24} {scenario.Title}");
        }

#if !NETFRAMEWORK && !WINDOWS && !RUNTIME_ASYNC
        writer.WriteLine($"{CrashProgramScenario.NamePattern,-24} One program of a crash-programs scenario, crashed in a process of its own");
#endif

        return 0;
    }

    /// <summary>Writes the name of each scenario this build runs, one per line, for the generator.</summary>
    public static int WriteHosted(TextWriter writer)
    {
        foreach (var scenario in Hosted.Concat(OneByOne))
        {
            writer.WriteLine(scenario.Name);
        }

        return 0;
    }
}
