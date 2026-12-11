// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>
/// The locks that threads of a dump wait for, who holds each and who waits for it, as <c>dumpminer locks --json</c>
/// writes it. Monitors (the C# <c>lock</c> statement) and <c>System.Threading.Lock</c>; events, semaphores, tasks and
/// reader-writer locks record no owner and are not listed.
/// </summary>
public sealed record LockReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the locks were read and every runtime in the dump was opened; partial when they were read but
    /// another runtime could not be opened; failed when they could not be read, with <see cref="ReasonCode"/> saying why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>
    /// Why the locks were not read: <c>no-runtime</c>, or <c>heap-not-in-dump</c> when the dump lacks the objects a lock
    /// and its owner are read from; null when they were read.
    /// </summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>
    /// Number of live managed threads blocked acquiring a lock: the waiters of every lock, and <see cref="UnknownWaiters"/>;
    /// 0 when the locks were not read.
    /// </summary>
    public required int Waiting { get; init; }

    /// <summary>The locks that at least one thread waits for, by the lowest waiting managed thread ID; empty when there are none or they were not read.</summary>
    public required IReadOnlyList<LockEntry> Locks { get; init; }

    /// <summary>Threads blocked acquiring a lock that could not be identified from their stack.</summary>
    public required IReadOnlyList<ThreadRef> UnknownWaiters { get; init; }

    /// <summary>Reads which lock each blocked thread of an open dump waits for, and who holds it.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="cancellationToken">Cancels reading the stacks and locks.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static LockReport Read(DumpSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        OutcomeReason? shortfall = RetainedAnalysis.Shortfall(session);
        LockTable? table = shortfall is null && session.Runtime is { } runtime
            ? new LockTable(runtime, new ThreadStacks(runtime, cancellationToken).Activities, cancellationToken)
            : null;
        LockEntry[] locks = [.. table?.Locks.Select(l => l.ToEntry()) ?? []];
        ThreadRef[] unknown = [.. table?.UnknownWaiters.Select(ClrMapping.Thread) ?? []];
        return new LockReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = RetainedAnalysis.StatusOf(dump, measured: table is not null),
            ReasonCode = shortfall,
            Waiting = locks.Sum(l => l.Waiters.Count) + unknown.Length,
            Locks = locks,
            UnknownWaiters = unknown,
        };
    }
}
