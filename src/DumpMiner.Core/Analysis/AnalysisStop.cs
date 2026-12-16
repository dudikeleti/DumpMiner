// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// Why an analysis ended before all its rules ran, and so what the rule that was running and the rules after it are
/// reported as.
/// </summary>
public sealed class AnalysisStop
{
    private readonly RuleOutcome _runningOutcome;
    private readonly string _running;
    private readonly string _notStarted;

    private AnalysisStop(OutcomeReason? reason, RuleOutcome runningOutcome, string running, string notStarted)
    {
        Reason = reason;
        _runningOutcome = runningOutcome;
        _running = running;
        _notStarted = notStarted;
    }

    /// <summary>The caller cancelled the analysis. The rules are cancelled without a reason, since the caller knows it.</summary>
    public static AnalysisStop Cancelled { get; } = new(
        null, RuleOutcome.Cancelled, "The analysis was cancelled.", "The analysis was cancelled before the check started.");

    /// <summary>
    /// The analysis ran past its time limit. The rules are cancelled with <see cref="OutcomeReason.TimeLimit"/>. The
    /// messages do not give the limit: a host that runs the analysis in an engine gives the engine only the time left.
    /// </summary>
    /// <param name="engineEnded">
    /// Whether the rule that was running did not stop when asked, so the engine process that ran it was ended.
    /// </param>
    public static AnalysisStop TimeLimit(bool engineEnded = false) => engineEnded ? TimeLimitEngineEnded : TimeLimitStopped;

    /// <summary>
    /// The engine process that ran the analysis ended unexpectedly. The rule that was running fails and the rules after
    /// it are cancelled, all with <see cref="OutcomeReason.EngineCrashed"/>.
    /// </summary>
    /// <param name="detail">How the engine ended, such as its exit code, or null.</param>
    public static AnalysisStop EngineCrashed(string? detail)
    {
        string how = detail is null ? string.Empty : $" ({detail})";
        return new(
            OutcomeReason.EngineCrashed,
            RuleOutcome.Failed,
            $"The analysis engine stopped while the check ran{how}, usually because the runtime's DAC crashed on a damaged dump.",
            $"The analysis engine stopped before the check started{how}.");
    }

    private static AnalysisStop TimeLimitStopped { get; } = new(
        OutcomeReason.TimeLimit,
        RuleOutcome.Cancelled,
        "The analysis ran past its time limit, so the check was stopped.",
        "The analysis ran past its time limit before the check started.");

    private static AnalysisStop TimeLimitEngineEnded { get; } = new(
        OutcomeReason.TimeLimit,
        RuleOutcome.Cancelled,
        "The analysis ran past its time limit, and the check did not stop, so the engine process that ran it was ended.",
        "The analysis ran past its time limit before the check started.");

    /// <summary>The reason code of the rules the stop ends; null for a cancellation the caller asked for.</summary>
    public OutcomeReason? Reason { get; }

    /// <summary>The outcome of <paramref name="rule"/>, which was running when the analysis stopped, or had not started.</summary>
    internal RuleCompleted Of(RuleDescriptor rule, bool running) => running
        ? AnalysisRecorder.WithoutFindings(rule, _runningOutcome, _running, Reason)
        : AnalysisRecorder.WithoutFindings(rule, RuleOutcome.Cancelled, _notStarted, Reason);
}
