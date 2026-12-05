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
        new DeadlockScenario(),
        new SyncOverAsyncScenario(),
        new EventHandlerLeakScenario(),
        new BlockedFinalizerScenario(),
        new LargeObjectCacheScenario(),
        new BusyLockScenario(),
        new BoundedCacheScenario(),
        new SlowFinalizerScenario(),
    ];

    public static Scenario? Find(string name) => All.FirstOrDefault(s => s.Name == name);
}
