// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Code;
using DumpMiner.Dumps;

namespace DumpMiner.Analysis;

/// <summary>
/// The code of a dump that sets a field, leaves it without a value, and uses it, or the result of a method, without a check
/// for null or zero, as <c>dumpminer usages --json</c> writes it. It needs no heap, and states what the code does and not
/// what the program did.
/// </summary>
public sealed record MemberUsageReport
{
    /// <summary>What <see cref="Read"/> takes for a target.</summary>
    public const string TargetHint = MemberFinder.Hint;

    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the code was searched and every runtime in the dump was opened; partial when it was searched but
    /// another runtime could not be opened; failed when no runtime could be opened, with <see cref="ReasonCode"/> saying
    /// why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the code was not searched; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The member asked for.</summary>
    public required string Target { get; init; }

    /// <summary>The code by member: one, or each of the methods that share the name; null when the code was not searched.</summary>
    public required IReadOnlyList<MemberUsage>? Members { get; init; }

    /// <summary>Searches the code of an open dump for a member.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="target">
    /// A field, a property or a method as <c>Namespace.Type.Member</c>, optionally after <c>Module.dll!</c>, any of them
    /// as <c>Module.dll!</c> and its metadata token, or a method's descriptor or an address in its native code.
    /// </param>
    /// <param name="options">Which places to list.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <exception cref="UnknownMethodException">The address or the token names no method.</exception>
    /// <exception cref="UnknownTypeException">No module of the dump defines the type, or the dump has no module of that name.</exception>
    /// <exception cref="ArgumentException">The type has no such member, or the name fits types of several modules; the message lists the choices.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static MemberUsageReport Read(DumpSession session, string target, MemberUsageOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        using var search = new MemberSearch(session);
        return search.Report(target, options, cancellationToken);
    }
}

/// <summary>Which places a <see cref="MemberUsageReport"/> lists.</summary>
public sealed record MemberUsageOptions
{
    /// <summary>Default <see cref="Top"/>.</summary>
    public const int DefaultTop = 100;

    /// <summary>Number of places of each kind to leave out first.</summary>
    public int Skip { get; init; }

    /// <summary>Most places of each kind listed; 0 for all.</summary>
    public int Top { get; init; } = DefaultTop;

    internal static void Validate(MemberUsageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Skip);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Top);
    }
}
