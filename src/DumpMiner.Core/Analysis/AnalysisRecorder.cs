// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using DumpMiner.Rules;

namespace DumpMiner.Analysis;

/// <summary>
/// Builds the report of an analysis from its rules' outcomes as they complete, in the order the runner runs them. The
/// runner builds its own reports with it, and a host that runs the analysis in an engine process uses it to build a
/// partial report when the engine stops before it answers; create one with <see cref="AnalysisRunner.Record"/>.
/// </summary>
public sealed class AnalysisRecorder
{
    private static readonly IReadOnlyDictionary<string, Evidence> Empty = new Dictionary<string, Evidence>();

    private readonly DumpSummary _dump;
    private readonly IReadOnlyList<IRule> _rules;
    private readonly AnalysisOptions _options;
    private readonly TimeProvider _time;
    private readonly long _started;
    private readonly double _openMs;
    private readonly bool _hasRuntime;
    private readonly List<RuleRun> _runs = [];
    private readonly List<Finding> _findings = [];
    private readonly List<CausalLink> _links = [];
    private readonly OrderedDictionary<string, Evidence> _evidence = new(StringComparer.Ordinal);
    private readonly OrderedDictionary<string, double> _ruleMs = new(StringComparer.Ordinal);
    private double? _firstFindingMs;
    private double? _firstVerdictMs;
    private bool _stopped;
    private bool _stageRan;

    internal AnalysisRecorder(DumpSummary dump, IReadOnlyList<IRule> rules, AnalysisOptions options, TimeProvider time, long started, double openMs)
    {
        _dump = dump;
        _rules = rules;
        _options = options;
        _time = time;
        _started = started;
        _openMs = openMs;
        _hasRuntime = dump.Runtimes.Any(r => r.Error is null);
    }

    /// <summary>The rule whose outcome comes next; null when every rule has one.</summary>
    internal IRule? Next => _runs.Count < _rules.Count ? _rules[_runs.Count] : null;

    /// <summary>
    /// Records the outcome of the next rule, and returns the verdict when the rule ends a stage of rules of one cost,
    /// at least one of which ran, and nothing was stopped.
    /// </summary>
    /// <exception cref="InvalidOperationException">The outcome is not of the rule that comes next.</exception>
    public StageCompleted? Add(RuleCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        RuleDescriptor rule = Next?.Descriptor ?? throw new InvalidOperationException($"Every rule already has an outcome, so {completed.Run.RuleId} cannot be added.");
        if (completed.Run.RuleId != rule.Id)
        {
            throw new InvalidOperationException($"The next rule is {rule.Id}, not {completed.Run.RuleId}.");
        }

        _runs.Add(completed.Run);
        _findings.AddRange(completed.Findings);
        _links.AddRange(completed.Links);
        foreach ((string id, Evidence item) in completed.Evidence)
        {
            _evidence.Add(id, item);
        }

        if (completed.Ms is { } ms)
        {
            _ruleMs.Add(rule.Id, ms);
            _stageRan = true;
        }

        if (completed.Findings.Count > 0)
        {
            _firstFindingMs ??= Elapsed();
        }

        _stopped |= completed.Run.Outcome == RuleOutcome.Cancelled;
        if (Next is { } next && next.Descriptor.Cost == rule.Cost)
        {
            return null;
        }

        bool stageRan = _stageRan;
        _stageRan = false;
        if (!_hasRuntime || !stageRan || _stopped)
        {
            return null;
        }

        _firstVerdictMs ??= Elapsed();
        return new StageCompleted(rule.Cost, VerdictBuilder.Build(_findings, _runs, _dump, _options.StatedTimeLimit ?? _options.TimeLimit));
    }

    /// <summary>The report, once every rule has an outcome.</summary>
    /// <exception cref="InvalidOperationException">A rule has no outcome yet.</exception>
    public AnalysisReport Complete()
    {
        if (Next is { } next)
        {
            throw new InvalidOperationException($"{next.Descriptor.Id} has no outcome yet.");
        }

        bool partial = _runs.Any(r => r.Outcome is RuleOutcome.Failed or RuleOutcome.Cancelled or RuleOutcome.Inconclusive) || _dump.Runtimes.Any(r => r.Error is not null);
        return new AnalysisReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = _dump,
            Status = !_hasRuntime ? AnalysisStatus.Failed : partial ? AnalysisStatus.Partial : AnalysisStatus.Complete,
            Verdict = _hasRuntime ? VerdictBuilder.Build(_findings, _runs, _dump, _options.StatedTimeLimit ?? _options.TimeLimit) : VerdictBuilder.NotAnalyzed(_dump),
            Findings = _hasRuntime ? _findings : [],
            Links = _hasRuntime ? _links : [],
            Evidence = _hasRuntime ? _evidence : Empty,
            Rules = _runs,
            Timing = Timing(),
        };
    }

    /// <summary>
    /// <paramref name="report"/>, which an engine wrote for the analysis this recorder recorded, with the times as the
    /// host saw them: from when opening the dump started.
    /// </summary>
    /// <exception cref="InvalidOperationException">A rule has no outcome, so the engine did not report every rule as it completed.</exception>
    internal AnalysisReport Adopt(AnalysisReport report) => Next is { } next
        ? throw new InvalidOperationException($"The engine answered without reporting {next.Descriptor.Id} as completed.")
        : report with { Timing = Timing() };

    private AnalysisTiming Timing() => new()
    {
        OpenMs = _openMs,
        FirstFindingMs = _firstFindingMs,
        FirstVerdictMs = _firstVerdictMs,
        TotalMs = Elapsed(),
        RuleMs = _ruleMs,
    };

    /// <summary>
    /// The report of an analysis that ended early because of <paramref name="stop"/>: the rule that comes next was
    /// running, unless <paramref name="ruleWasRunning"/> is false, and the ones after it had not started. Rules that
    /// the runner would not have run anyway, because of their cost or because no runtime opened, are reported as
    /// skipped, as the runner reports them.
    /// </summary>
    public AnalysisReport Stop(AnalysisStop stop, bool ruleWasRunning = true)
    {
        ArgumentNullException.ThrowIfNull(stop);
        _stopped = true;
        bool running = ruleWasRunning;
        while (Next is { } next)
        {
            if (Unevaluated(next.Descriptor) is { } skipped)
            {
                Add(skipped);
                continue;
            }

            Add(stop.Of(next.Descriptor, running));
            running = false;
        }

        return Complete();
    }

    /// <summary>The outcome of a rule that does not run on this dump with these options; null for a rule that runs.</summary>
    internal RuleCompleted? Unevaluated(RuleDescriptor rule) =>
        rule.Cost > _options.MaxCost ? WithoutFindings(rule, RuleOutcome.Skipped, $"Its cost ({rule.Cost}) is above the limit ({_options.MaxCost}).", OutcomeReason.CostLimit)
        : !_hasRuntime ? WithoutFindings(rule, RuleOutcome.Skipped, "No .NET runtime in the dump could be opened.", OutcomeReason.NoRuntime)
        : null;

    internal static RuleCompleted WithoutFindings(RuleDescriptor rule, RuleOutcome outcome, string message, OutcomeReason? reason = null) =>
        new(Entry(rule, outcome, message, reason), [], Empty);

    internal static RuleRun Entry(RuleDescriptor rule, RuleOutcome outcome, string? message, OutcomeReason? reason = null, string? exactMessage = null) => new()
    {
        RuleId = rule.Id,
        Title = rule.Title,
        Problem = rule.Problem,
        Cost = rule.Cost,
        HelpUri = rule.HelpUri,
        Outcome = outcome,
        Message = message,
        ExactMessage = exactMessage == message ? null : exactMessage,
        ReasonCode = reason,
        FindingIds = [],
        EvidenceIds = [],
        Subjects = [],
    };

    private double Elapsed() => Math.Round(_time.GetElapsedTime(_started).TotalMilliseconds, 3);
}
