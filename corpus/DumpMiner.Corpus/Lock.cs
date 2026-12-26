// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

#if NETCOREAPP && !NET9_0_OR_GREATER
namespace System.Threading;

/// <summary>What the scenarios use of .NET 9's <c>Lock</c>, over a monitor, for the build that runs on .NET 8.</summary>
internal sealed class Lock
{
    private readonly object _monitor = new();

    // The compiler asks for this by name in a lock statement on such an object.
    public Scope EnterScope()
    {
        Enter();
        return new Scope(this);
    }

    public void Enter() => Monitor.Enter(_monitor);

    public bool TryEnter() => Monitor.TryEnter(_monitor);

    public void Exit() => Monitor.Exit(_monitor);

    public ref struct Scope(Lock entered)
    {
        public readonly void Dispose() => entered.Exit();
    }
}
#endif
