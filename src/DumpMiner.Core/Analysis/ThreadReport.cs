// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>
/// The threads of a dump, as <c>dumpminer threads --json</c> writes it: every thread in a table, as SOS's
/// <c>clrthreads</c> lists them, and the live managed threads grouped by identical stack, largest group first. The
/// groups are those the rules cite as <see cref="ThreadGroupEvidence"/>.
/// </summary>
public sealed record ThreadReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the threads were read and every runtime in the dump was opened; partial when the threads were read
    /// but another runtime could not be opened, or a damaged dump lost some of the threads or what they run, with
    /// <see cref="ReasonCode"/> <c>dump-damaged</c>; failed when no runtime could be opened, with <see cref="ReasonCode"/>
    /// <c>no-runtime</c>.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the threads were not read, or not all of them; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Number of live managed threads.</summary>
    public required int Threads { get; init; }

    /// <summary>Threads with identical stacks, most threads first; empty when the threads were not read.</summary>
    public required IReadOnlyList<ThreadGroupEvidence> Groups { get; init; }

    /// <summary>
    /// Every thread the runtime keeps a record of, running, ended or not started yet, in the runtime's order, as SOS's
    /// <c>clrthreads</c> lists them, then each operating system thread of the dump the runtime has no record of, in the
    /// dump's order; empty when the threads were not read.
    /// </summary>
    public required IReadOnlyList<ThreadDetails> ThreadList { get; init; }

    /// <summary>Reads the threads of an open dump, and the stacks of the live managed ones, and groups identical stacks.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="cancellationToken">Cancels reading the stacks.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ThreadReport Read(DumpSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        ThreadStacks? stacks = session.Runtime is { } runtime ? new ThreadStacks(runtime, session.Dac, cancellationToken) : null;
        OutcomeReason? shortfall = stacks is null ? OutcomeReason.NoRuntime : stacks.LostThreads > 0 || stacks.LostStacks > 0 ? OutcomeReason.DumpDamaged : null;
        IReadOnlyList<ThreadGroupEvidence> groups = stacks?.Groups ?? [];
        IReadOnlyList<ThreadDetails> threads = stacks is null ? [] : new ThreadTable(session.Runtime!, cancellationToken).Rows(stacks, cancellationToken);
        return new ThreadReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = RetainedAnalysis.StatusOf(dump, shortfall),
            ReasonCode = shortfall,
            Threads = groups.Sum(g => g.Threads.Count),
            Groups = groups,
            ThreadList = threads,
        };
    }
}
