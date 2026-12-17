// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Engine;

/// <summary>
/// Runs an analysis in an engine process and ends with a report even when the engine does not answer: the engine's
/// own report, or one built from the rules the engine reported as completed before it stopped.
/// </summary>
public static class EngineAnalysis
{
    /// <summary>
    /// How long after <see cref="AnalyzeRequest.TimeLimitSeconds"/> the host waits for the engine to stop the analysis
    /// itself, which gives the report of the rule that was running, before it cancels the request. An engine that then
    /// does not answer within <see cref="EngineLaunch.CancelGracePeriod"/> is ended.
    /// </summary>
    public static TimeSpan LimitGrace { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Runs the analysis <paramref name="options"/> describe on the dump <paramref name="engine"/> has open. When the
    /// engine ends before it answers, because it crashed, or because it was ended when it did not stop at the time
    /// limit or at <paramref name="cancellationToken"/>, the report is a partial one built from the rules the engine
    /// reported as completed; the engine is then unusable.
    /// </summary>
    /// <param name="engine">An engine with <paramref name="dump"/> open.</param>
    /// <param name="runner">A runner with the engine's rules, which gives the rules that did not complete their outcomes.</param>
    /// <param name="dump">The dump the engine has open.</param>
    /// <param name="options">
    /// The rules to run and the time left for them in <see cref="AnalysisOptions.TimeLimit"/>; when no time is left, the
    /// engine is not asked and every rule is reported as cut off by the time limit.
    /// </param>
    /// <param name="opening">How long opening the dump took; the report's times count from when it started.</param>
    /// <param name="completed">Receives each rule's outcome as it completes.</param>
    /// <param name="cancellationToken">Cancels the analysis, which then ends with a partial report.</param>
    /// <exception cref="ArgumentException"><see cref="AnalysisOptions.RuleIds"/> names an unknown rule.</exception>
    /// <exception cref="EngineException">The engine refused the request, or did not report its rules as they completed.</exception>
    public static Task<AnalysisReport> AnalyzeAsync(
        EngineClient engine,
        AnalysisRunner runner,
        DumpSummary dump,
        AnalysisOptions options,
        TimeSpan opening,
        Action<RuleCompleted>? completed,
        CancellationToken cancellationToken) =>
        AnalyzeAsync(engine, runner, dump, options, opening, completed, stageCompleted: null, cancellationToken);

    /// <inheritdoc cref="AnalyzeAsync(EngineClient, AnalysisRunner, DumpSummary, AnalysisOptions, TimeSpan, Action{RuleCompleted}?, CancellationToken)"/>
    /// <param name="engine">An engine with <paramref name="dump"/> open.</param>
    /// <param name="runner">A runner with the engine's rules, which gives the rules that did not complete their outcomes.</param>
    /// <param name="dump">The dump the engine has open.</param>
    /// <param name="options">
    /// The rules to run and the time left for them in <see cref="AnalysisOptions.TimeLimit"/>; when no time is left, the
    /// engine is not asked and every rule is reported as cut off by the time limit.
    /// </param>
    /// <param name="opening">How long opening the dump took; the report's times count from when it started.</param>
    /// <param name="completed">Receives each rule's outcome as it completes.</param>
    /// <param name="stageCompleted">
    /// Receives the verdict so far each time the rules of one cost have completed, so that a first verdict can be shown
    /// while more expensive rules still run.
    /// </param>
    /// <param name="cancellationToken">Cancels the analysis, which then ends with a partial report.</param>
    public static Task<AnalysisReport> AnalyzeAsync(
        EngineClient engine,
        AnalysisRunner runner,
        DumpSummary dump,
        AnalysisOptions options,
        TimeSpan opening,
        Action<RuleCompleted>? completed,
        Action<StageCompleted>? stageCompleted,
        CancellationToken cancellationToken) =>
        AnalyzeAsync(
            engine,
            runner,
            dump,
            options,
            opening,
            progress: (rule, stage) =>
            {
                completed?.Invoke(rule);
                if (stage is not null)
                {
                    stageCompleted?.Invoke(stage);
                }
            },
            cancellationToken);

    /// <inheritdoc cref="AnalyzeAsync(EngineClient, AnalysisRunner, DumpSummary, AnalysisOptions, TimeSpan, Action{RuleCompleted}?, CancellationToken)"/>
    /// <param name="engine">An engine with <paramref name="dump"/> open.</param>
    /// <param name="runner">A runner with the engine's rules, which gives the rules that did not complete their outcomes.</param>
    /// <param name="dump">The dump the engine has open.</param>
    /// <param name="options">
    /// The rules to run and the time left for them in <see cref="AnalysisOptions.TimeLimit"/>; when no time is left, the
    /// engine is not asked and every rule is reported as cut off by the time limit.
    /// </param>
    /// <param name="opening">How long opening the dump took; the report's times count from when it started.</param>
    /// <param name="progress">
    /// Receives each rule's outcome as it completes, together with the verdict so far when the rule completes the rules
    /// of its cost, so that a first verdict can be shown while more expensive rules still run; null otherwise.
    /// </param>
    /// <param name="cancellationToken">Cancels the analysis, which then ends with a partial report.</param>
    public static async Task<AnalysisReport> AnalyzeAsync(
        EngineClient engine,
        AnalysisRunner runner,
        DumpSummary dump,
        AnalysisOptions options,
        TimeSpan opening,
        Action<RuleCompleted, StageCompleted?>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(options);
        if (options.TimeLimit <= TimeSpan.Zero)
        {
            return runner.Record(dump, options with { TimeLimit = null }, opening).Stop(AnalysisStop.TimeLimit(), ruleWasRunning: false);
        }

        AnalysisRecorder recorder = runner.Record(dump, options, opening);
        var request = new AnalyzeRequest
        {
            Rules = options.RuleIds?.Order(StringComparer.Ordinal).ToList(),
            MaxCost = options.MaxCost,
            TimeLimitSeconds = options.TimeLimit?.TotalSeconds,
            StatedTimeLimitSeconds = options.StatedTimeLimit?.TotalSeconds,
        };
        using var backstop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (options.TimeLimit is { } limit)
        {
            backstop.CancelAfter(limit + LimitGrace);
        }

        bool anyCompleted = false;
        InvalidOperationException? unexpected = null;
        AnalysisReport report;
        try
        {
            report = await engine.RequestAsync(
                EngineProtocol.Analyze,
                request,
                EngineJsonContext.Default.AnalyzeRequest,
                AnalysisJsonContext.Default.AnalysisReport,
                (method, parameters) =>
                {
                    if (unexpected is null
                        && method == EngineProtocol.AnalyzeProgressNotification
                        && parameters.Deserialize(EngineJsonContext.Default.AnalyzeProgress)?.ToRuleCompleted() is { } rule)
                    {
                        StageCompleted? stage;
                        try
                        {
                            stage = recorder.Add(rule);
                        }
                        catch (InvalidOperationException ex)
                        {
                            unexpected = ex;
                            return;
                        }

                        anyCompleted = true;
                        progress?.Invoke(rule, stage);
                    }
                },
                backstop.Token).ConfigureAwait(false);
        }
        catch (EngineException) when (unexpected is not null)
        {
            throw Unexpected(unexpected);
        }
        catch (EngineException ex) when (ex is EngineCrashedException || (ex.Error.Code == ErrorCode.Cancelled && backstop.IsCancellationRequested))
        {
            // Progress tells which rules completed, not which one started: an engine that crashes, or ends after a
            // rule completed, is taken to have been running the next one. One that answers "cancelled" without having
            // run anything was asked before the analysis started.
            bool ruleWasRunning = ex is EngineCrashedException || anyCompleted;
            AnalysisStop stop = cancellationToken.IsCancellationRequested ? AnalysisStop.Cancelled
                : backstop.IsCancellationRequested ? AnalysisStop.TimeLimit(engineEnded: ex is EngineCrashedException)
                : AnalysisStop.EngineCrashed(ex is EngineCrashedException crashed ? string.Create(CultureInfo.InvariantCulture, $"exit code {crashed.ExitCode}") : null);
            return recorder.Stop(stop, ruleWasRunning);
        }

        try
        {
            return unexpected is null ? recorder.Adopt(report) : throw Unexpected(unexpected);
        }
        catch (InvalidOperationException ex)
        {
            throw Unexpected(ex);
        }
    }

    private static EngineException Unexpected(Exception ex) =>
        new(new ErrorDetail { Code = ErrorCode.InternalError, Message = $"The engine's report of its progress did not match the analysis: {ex.Message}" });
}
