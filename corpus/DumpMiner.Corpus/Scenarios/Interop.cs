// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Interop;

internal sealed class NativeHandleWrapper
{
    private static readonly ManualResetEventSlim NeverSet = new();
    private static int s_finalizing;

    public static ManualResetEventSlim FinalizerBlocked { get; } = new();

    ~NativeHandleWrapper()
    {
        // The defect: a finalizer that waits on something another thread was supposed to signal.
        if (Interlocked.Exchange(ref s_finalizing, 1) == 0)
        {
            FinalizerBlocked.Set();
            NeverSet.Wait();
        }
    }
}

internal sealed class SpoolFileHandle
{
    private static int s_finalizing;

    public static ManualResetEventSlim FinalizerAsleep { get; } = new();

    ~SpoolFileHandle()
    {
        // The defect: the finalizer sleeps until the spooler interrupts it, and nothing ever does.
        if (Interlocked.Exchange(ref s_finalizing, 1) == 0)
        {
            FinalizerAsleep.Set();
            Thread.Sleep(Timeout.Infinite);
        }
    }
}

internal sealed class SlowHandleWrapper
{
    private static int s_finalized;

    public static int Finalized => Volatile.Read(ref s_finalized);

    ~SlowHandleWrapper()
    {
        // Slow, not blocked: every release takes a while, then returns.
        Thread.Sleep(20);
        Interlocked.Increment(ref s_finalized);
    }
}
