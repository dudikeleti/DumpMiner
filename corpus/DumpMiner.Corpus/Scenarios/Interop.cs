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
