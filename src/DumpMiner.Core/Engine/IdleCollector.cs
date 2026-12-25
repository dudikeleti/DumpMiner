// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Engine;

/// <summary>
/// Gives back the memory that answered requests left behind, once a process that serves requests has had none for a
/// moment. .NET collects garbage when a program allocates, so a process that only waits keeps all of it: gigabytes
/// after the analysis of a large dump.
/// </summary>
public sealed class IdleCollector : IDisposable
{
    /// <summary>How long no request has run when the memory is given back.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(1);

    // The array pools of .NET keep an array until two collections half a minute apart find it unused, unless memory is
    // short. ClrMD takes one from them for the references of each object: 768 MB for a dictionary of 20 million items.
    internal static readonly TimeSpan PoolDelay = TimeSpan.FromSeconds(40);

    private readonly Lock _lock = new();
    private readonly ITimer _timer;
    private readonly Action _collect;
    private int _running;
    private bool _collected;

    /// <summary>Creates a collector for a process that has not had a request yet.</summary>
    public IdleCollector()
        : this(TimeProvider.System, Collect)
    {
    }

    internal IdleCollector(TimeProvider time, Action collect)
    {
        _collect = collect;
        _timer = time.CreateTimer(static state => ((IdleCollector)state!).OnIdle(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>A request starts.</summary>
    public void Enter()
    {
        lock (_lock)
        {
            _running++;
            _collected = false;
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>A request that called <see cref="Enter"/> ended.</summary>
    public void Exit()
    {
        lock (_lock)
        {
            if (--_running == 0)
            {
                _timer.Change(Delay, Timeout.InfiniteTimeSpan);
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _timer.Dispose();

    private static void Collect()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

        // What finalizers let go of is garbage only now.
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private void OnIdle()
    {
        lock (_lock)
        {
            // A request may have started after the timer fired.
            if (_running > 0)
            {
                return;
            }

            if (!_collected)
            {
                _collected = true;
                _timer.Change(PoolDelay, Timeout.InfiniteTimeSpan);
            }
        }

        _collect();
    }
}
