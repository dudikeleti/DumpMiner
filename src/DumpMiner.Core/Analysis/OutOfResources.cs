// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// Errors that mean DumpMiner ran out of memory or of stack space: a limit of the machine or of the request, not a bug
/// and not a damaged dump. Every place that turns an exception into an error or a failed rule asks here first.
/// </summary>
public static class OutOfResources
{
    private const string Memory = "memory";

    private const string MemoryHint =
        "This is a limit of the machine, not a bug: run DumpMiner where it can use more memory, ask for less at a time, or run the same request with the command-line tool (dumpminer) on a machine with more memory.";

    private const string StackHint =
        "This is a limit, not a bug: what DumpMiner read is nested deeper than it can follow. Ask for less at a time, such as one method or object instead of a whole type or heap.";

    /// <summary>What ran out, "memory" or "stack space", when <paramref name="exception"/> says DumpMiner ran out of it; otherwise null.</summary>
    /// <remarks>
    /// ClrMD's memory-mapped reader reports a read past the end of a cut-short dump as running out of memory, with the
    /// read's error inside: that is a damaged dump, not a limit.
    /// </remarks>
    public static string? What(Exception exception) => exception switch
    {
        OutOfMemoryException { InnerException: IOException } => null,
        OutOfMemoryException => Memory,
        InsufficientExecutionStackException => "stack space",
        _ => null,
    };

    /// <summary>The error of a request that ran out, or null when <paramref name="exception"/> is not such an error.</summary>
    /// <param name="exception">What the request threw.</param>
    /// <param name="task">What DumpMiner was doing, to follow "while", such as "it ran the retained command".</param>
    public static ErrorDetail? Error(Exception exception, string task) => What(exception) is { } what
        ? new ErrorDetail { Code = ErrorCode.ResourceLimit, Message = $"DumpMiner ran out of {what} while {task}.", Hint = Hint(what) }
        : null;

    /// <summary>The message of a rule that failed because DumpMiner ran out of <paramref name="what"/>, as <see cref="What"/> names it.</summary>
    public static string RuleMessage(string what) => $"DumpMiner ran out of {what} while it ran this rule.";

    /// <summary>Whether <paramref name="run"/> failed because DumpMiner ran out of memory, rather than of stack space.</summary>
    internal static bool RanOutOfMemory(RuleRun run) => run.Message == RuleMessage(Memory);

    /// <summary>What helps when DumpMiner ran out of <paramref name="what"/>, as <see cref="What"/> names it.</summary>
    public static string Hint(string what) => what == Memory ? MemoryHint : StackHint;
}
