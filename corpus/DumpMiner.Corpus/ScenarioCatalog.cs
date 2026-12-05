// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Corpus.Scenarios;

namespace DumpMiner.Corpus;

/// <summary>Every scenario in the corpus.</summary>
internal static class ScenarioCatalog
{
    public static IReadOnlyList<Scenario> All { get; } =
    [
        new IdleScenario(),
        new UnhandledExceptionScenario(),
        new AsyncVoidCrashScenario(),
        DeadlockScenario.TwoThreads,
        DeadlockScenario.ThreeThreads,
        DeadlockScenario.ThreadingLock,
        SyncOverAsyncScenario.GetResult,
        SyncOverAsyncScenario.Result,
        new EventHandlerLeakScenario(),
        new SingletonEventLeakScenario(),
        new BlockedFinalizerScenario(),
        new FinalizerLockWaitScenario(),
        new LargeObjectCacheScenario(),
        new DictionaryCacheScenario(),
        new BusyLockScenario(),
        new BoundedCacheScenario(),
        new SlowFinalizerScenario(),
        new HandledExceptionScenario(),
        new AwaitingRequestsScenario(),
        new SubscribedWidgetsScenario(),
        new LargeHeapScenario(),
    ];

    public static Scenario? Find(string name) => All.FirstOrDefault(s => s.Name == name);
}
