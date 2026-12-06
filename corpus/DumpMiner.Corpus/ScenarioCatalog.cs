// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Corpus.Scenarios;

namespace DumpMiner.Corpus;

/// <summary>Every scenario in the corpus.</summary>
internal static class ScenarioCatalog
{
    public static IReadOnlyList<Scenario> All { get; } =
#if NETFRAMEWORK
        // The .NET Framework build hosts only the scenarios whose code compiles there.
        [DeadlockScenario.TwoThreads, DeadlockScenario.ThreeThreads, LohFragmentationScenario.Fragmented, LohFragmentationScenario.Compacted];
#else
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
        new BatchInProgressScenario(),
        LohFragmentationScenario.Fragmented,
        LohFragmentationScenario.Compacted,
        LohFragmentationScenario.FewHoles,
        LohFragmentationScenario.MostlyLive,
        LohFragmentationScenario.OutOfMemory,
        new LargeHeapScenario(),
    ];
#endif

    public static Scenario? Find(string name) => All.FirstOrDefault(s => s.Name == name);

    /// <summary>Writes one line per scenario: its name, then its title.</summary>
    public static int WriteList(TextWriter writer)
    {
        foreach (var scenario in All)
        {
            writer.WriteLine($"{scenario.Name,-24} {scenario.Title}");
        }

        return 0;
    }
}
