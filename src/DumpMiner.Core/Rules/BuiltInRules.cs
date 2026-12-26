// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Rules;

/// <summary>The rules DumpMiner runs by default.</summary>
internal static class BuiltInRules
{
    public static IReadOnlyList<IRule> Create() =>
    [
        new ExceptionInFlightRule(),
        new UnhandledExceptionRule(),
        new FatalErrorRule(),
        new InvalidILRule(),
        new DeadlockRule(),
        new LockContentionRule(),
        new BlockedFinalizerRule(),
        new SyncOverAsyncRule(),
        new ThreadPoolStarvationRule(),
        new ExcessiveThreadsRule(),
        new HighCpuRule(),
        new UnobservedTaskExceptionRule(),
        new AsyncHangRule(),
        new ExceptionStormRule(),
        new MissingValueRule(),
        new MemberUsageRule(),
        new EventSubscriberLeakRule(),
        new AppendOnlyCollectionRule(),
        new QueueBacklogRule(),
        new MemoryCacheWithoutLimitRule(),
        new LongLivedDbContextRule(),
        new LargeRetentionRule(),
        new FinalizerBacklogRule(),
        new LohFragmentationRule(),
        new TimerLeakRule(),
        new HttpClientMisuseRule(),
        new HashCollisionsRule(),
        new NativeMemoryRule(),
        new RepeatedAssemblyRule(),
    ];
}
