// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Registry;

internal sealed class HandleRegistry
{
    public static readonly HandleRegistry Shared = new();

    private int _released;

    /// <summary>Holds the registry lock until <paramref name="resume"/> is set.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Compact(ManualResetEventSlim locked, ManualResetEventSlim resume)
    {
        lock (this)
        {
            locked.Set();
            resume.Wait();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Release()
    {
        lock (this)
        {
            _released++;
        }
    }
}

internal sealed class RegisteredHandle
{
    public static ManualResetEventSlim FinalizerStarted { get; } = new();

    // The defect: a finalizer that takes a lock which other threads may hold for as long as they like.
    ~RegisteredHandle()
    {
        FinalizerStarted.Set();
        HandleRegistry.Shared.Release();
    }
}
