// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// The caller's cancellation joined with an optional time limit, keeping track of which of the two stopped the work.
/// </summary>
internal sealed class AnalysisDeadline : IDisposable
{
    private readonly CancellationTokenSource? _limit;
    private readonly CancellationTokenSource? _linked;
    private volatile bool _limitPassedFirst;

    public AnalysisDeadline(TimeSpan? limit, TimeProvider time, CancellationToken caller)
    {
        Caller = caller;
        Limit = limit;
        if (limit is { } value)
        {
            _limit = new CancellationTokenSource(value, time);
            _linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _limit.Token);

            // A host that sees the limit pass cancels too, after a grace period; the limit still stopped the work.
            // Callbacks run last registered first, so this one runs before the linked token wakes the work.
            _limit.Token.Register(() => _limitPassedFirst = !caller.IsCancellationRequested);
        }
    }

    /// <summary>The caller's cancellation.</summary>
    public CancellationToken Caller { get; }

    /// <summary>The time limit; null for none.</summary>
    public TimeSpan? Limit { get; }

    /// <summary>Cancelled when the caller cancels or the limit passes.</summary>
    public CancellationToken Token => _linked?.Token ?? Caller;

    /// <summary>Whether the limit passed before the caller cancelled.</summary>
    public bool LimitPassed => _limitPassedFirst;

    /// <summary>What stopped the work, once <see cref="Token"/> is cancelled.</summary>
    public AnalysisStop Stop => LimitPassed ? AnalysisStop.TimeLimit() : AnalysisStop.Cancelled;

    public void Dispose()
    {
        _linked?.Dispose();
        _limit?.Dispose();
    }
}
