// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Dumps;
using DumpMiner.Rules;

namespace DumpMiner.Analysis;

/// <summary>
/// Runs rules on a dump: cheaper rules first, one at a time, in ID order within a cost, so IDs in the report are
/// deterministic. A rule that throws is reported as failed and the others still run. A rule that rules its problem
/// out on a dump that lacks the heap data it reads (<see cref="RuleDescriptor.HeapAccess"/>) is reported as
/// inconclusive.
/// </summary>
public sealed class AnalysisRunner
{
    private readonly IReadOnlyList<IRule> _rules;
    private readonly TimeProvider _time;

    /// <summary>Creates a runner for <paramref name="rules"/>.</summary>
    /// <exception cref="ArgumentException">Two rules have the same ID, or a rule that walks the heap declares no heap access.</exception>
    public AnalysisRunner(IEnumerable<IRule> rules, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        _rules = [.. rules.OrderBy(r => r.Descriptor.Cost).ThenBy(r => r.Descriptor.Id, StringComparer.Ordinal)];
        if (_rules.CountBy(r => r.Descriptor.Id).FirstOrDefault(c => c.Value > 1) is { Key: { } duplicate })
        {
            throw new ArgumentException($"Two rules have the ID {duplicate}.", nameof(rules));
        }

        if (_rules.FirstOrDefault(r => r.Descriptor is { Cost: RuleCost.Heap, HeapAccess: HeapAccess.None }) is { } unguarded)
        {
            throw new ArgumentException($"{unguarded.Descriptor.Id} walks the heap, so its heap access cannot be None.", nameof(rules));
        }

        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Creates a runner with DumpMiner's built-in rules.</summary>
    public static AnalysisRunner CreateDefault() => new(BuiltInRules.Create());

    /// <summary>The rules, in the order they run.</summary>
    public IEnumerable<RuleDescriptor> Rules => _rules.Select(r => r.Descriptor);

    /// <summary>Analyses the dump at <paramref name="dumpPath"/> and returns the report.</summary>
    /// <exception cref="FileNotFoundException">The dump does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a dump ClrMD can read.</exception>
    /// <exception cref="ArgumentException"><see cref="AnalysisOptions.RuleIds"/> names an unknown rule, or the symbol options name a server that cannot be used.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled while the dump was opened, before any rule ran.</exception>
    public AnalysisReport Analyze(string dumpPath, AnalysisOptions? options = null, CancellationToken cancellationToken = default)
    {
        foreach (AnalysisUpdate update in Run(dumpPath, options, cancellationToken))
        {
            if (update is AnalysisCompleted completed)
            {
                return completed.Report;
            }
        }

        throw new InvalidOperationException("The analysis ended without a report.");
    }

    /// <summary>
    /// Analyses the dump at <paramref name="dumpPath"/> and reports progress as it happens; the last update is
    /// <see cref="AnalysisCompleted"/>. The dump is opened when enumeration starts and closed when it ends, so
    /// opening errors are thrown from the first <c>MoveNext</c>. Cancellation while the dump is opened throws
    /// <see cref="OperationCanceledException"/> from there too; later, it ends the analysis with a partial report.
    /// </summary>
    /// <exception cref="ArgumentException"><see cref="AnalysisOptions.RuleIds"/> names an unknown rule.</exception>
    public IEnumerable<AnalysisUpdate> Run(string dumpPath, AnalysisOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(dumpPath);
        options ??= new AnalysisOptions();
        CheckRuleIds(options);
        return OpenAndRun(dumpPath, options, cancellationToken);
    }

    /// <summary>
    /// Analyses a dump that is already open, for example one an engine keeps open between requests, and reports
    /// progress as <see cref="Run(string, AnalysisOptions?, CancellationToken)"/> does, without its
    /// <see cref="DumpOpened"/>. <see cref="AnalysisOptions.Dump"/> is not used, and the report's open time is 0.
    /// Cancellation ends the analysis with a partial report.
    /// </summary>
    /// <exception cref="ArgumentException"><see cref="AnalysisOptions.RuleIds"/> names an unknown rule.</exception>
    public IEnumerable<AnalysisUpdate> Run(DumpSession session, AnalysisOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        options ??= new AnalysisOptions();
        CheckRuleIds(options);
        AnalysisState? state = session.Runtime is { } runtime ? new AnalysisState(session.Summary, runtime, cancellationToken) : null;
        return Execute(session.Summary, state, options, _time.GetTimestamp(), openMs: 0, cancellationToken);
    }

    private void CheckRuleIds(AnalysisOptions options)
    {
        if (options.RuleIds?.FirstOrDefault(id => !_rules.Any(r => r.Descriptor.Id == id)) is { } unknown)
        {
            throw new ArgumentException($"There is no rule {unknown}.", nameof(options));
        }
    }

    internal IEnumerable<AnalysisUpdate> Execute(DumpSummary dump, AnalysisState? state, AnalysisOptions options, long started, double openMs, CancellationToken cancellationToken)
    {
        List<IRule> selected = options.RuleIds is { } ids ? [.. _rules.Where(r => ids.Contains(r.Descriptor.Id))] : [.. _rules];
        List<RuleRun> runs = new(selected.Count);
        var ruleMs = new OrderedDictionary<string, double>(StringComparer.Ordinal);
        double? firstFindingMs = null;
        double? firstVerdictMs = null;
        bool cancelled = false;
        bool stageRan = false;
        for (int i = 0; i < selected.Count; i++)
        {
            RuleDescriptor descriptor = selected[i].Descriptor;
            RuleCompleted completed;
            if (descriptor.Cost > options.MaxCost)
            {
                completed = WithoutFindings(descriptor, RuleOutcome.Skipped, $"Its cost ({descriptor.Cost}) is above the limit ({options.MaxCost}).", OutcomeReason.CostLimit);
            }
            else if (state is null)
            {
                completed = WithoutFindings(descriptor, RuleOutcome.Skipped, "No .NET runtime in the dump could be opened.", OutcomeReason.NoRuntime);
            }
            else if (cancelled || cancellationToken.IsCancellationRequested)
            {
                completed = WithoutFindings(descriptor, RuleOutcome.Cancelled, "The analysis was cancelled before the rule started.");
            }
            else
            {
                long ruleStarted = _time.GetTimestamp();
                completed = Evaluate(selected[i], state, cancellationToken);
                ruleMs.Add(descriptor.Id, Elapsed(ruleStarted));
                stageRan = true;
            }

            cancelled |= completed.Run.Outcome == RuleOutcome.Cancelled;
            runs.Add(completed.Run);
            if (completed.Findings.Count > 0)
            {
                firstFindingMs ??= Elapsed(started);
            }

            yield return completed;

            if (i == selected.Count - 1 || selected[i + 1].Descriptor.Cost != descriptor.Cost)
            {
                if (state is not null && stageRan && !cancelled)
                {
                    firstVerdictMs ??= Elapsed(started);
                    yield return new StageCompleted(descriptor.Cost, VerdictBuilder.Build(state.Findings, runs, state.HeapState));
                }

                stageRan = false;
            }
        }

        var timing = new AnalysisTiming
        {
            OpenMs = openMs,
            FirstFindingMs = firstFindingMs,
            FirstVerdictMs = firstVerdictMs,
            TotalMs = Elapsed(started),
            RuleMs = ruleMs,
        };
        yield return new AnalysisCompleted(state is null
            ? Report(dump, AnalysisStatus.Failed, VerdictBuilder.NotAnalyzed(dump), [], [], Empty, runs, timing)
            : Report(
                dump,
                runs.Any(r => r.Outcome is RuleOutcome.Failed or RuleOutcome.Cancelled or RuleOutcome.Inconclusive) || dump.Runtimes.Any(r => r.Error is not null)
                    ? AnalysisStatus.Partial
                    : AnalysisStatus.Complete,
                VerdictBuilder.Build(state.Findings, runs, state.HeapState),
                state.Findings,
                state.Links,
                state.Evidence,
                runs,
                timing));
    }

    private static readonly IReadOnlyDictionary<string, Evidence> Empty = new Dictionary<string, Evidence>();

    private IEnumerable<AnalysisUpdate> OpenAndRun(string dumpPath, AnalysisOptions options, CancellationToken cancellationToken)
    {
        long started = _time.GetTimestamp();
        using DumpSession session = DumpSession.Open(dumpPath, options.Dump, cancellationToken);
        double openMs = Elapsed(started);
        yield return new DumpOpened(session.Summary);

        using AnalysisState? state = session.Runtime is { } runtime ? new AnalysisState(session.Summary, runtime, cancellationToken) { MemoryMap = session.MemoryMap } : null;
        foreach (AnalysisUpdate update in Execute(session.Summary, state, options, started, openMs, cancellationToken))
        {
            yield return update;
        }
    }

    private static RuleCompleted Evaluate(IRule rule, AnalysisState state, CancellationToken cancellationToken)
    {
        RuleDescriptor descriptor = rule.Descriptor;
        var context = new RuleContext(state, descriptor);
        RuleRun run;
        IReadOnlyList<CausalLink> links;
        try
        {
            RuleResult result = rule.Evaluate(context, cancellationToken);
            if (RuleOutputValidator.Validate(result, context, state) is { } error)
            {
                return WithoutFindings(descriptor, RuleOutcome.Failed, $"The rule returned an invalid result: {error}");
            }

            (run, links) = result.Value switch
            {
                Detected detected => (Entry(descriptor, RuleOutcome.Found, detected.Note) with { FindingIds = [.. detected.Findings.Select(f => f.Id), .. detected.ReportedBy] }, detected.Links),
                RuledOut ruledOut when state.HeapState.Shortfall(descriptor.HeapAccess) is { } code =>
                    (Entry(descriptor, RuleOutcome.Inconclusive, $"{ruledOut.Reason} This does not rule the problem out, because {state.HeapState.Explain(code)}.", code) with { EvidenceIds = ruledOut.EvidenceIds, Subjects = ruledOut.Subjects }, []),
                RuledOut ruledOut => (Entry(descriptor, RuleOutcome.RuledOut, ruledOut.Reason) with { EvidenceIds = ruledOut.EvidenceIds, Subjects = ruledOut.Subjects }, []),
                NotApplicable notApplicable => (Entry(descriptor, RuleOutcome.NotApplicable, notApplicable.Reason), []),
                Inconclusive inconclusive => (Entry(descriptor, RuleOutcome.Inconclusive, inconclusive.Reason, inconclusive.Code), []),
                _ => throw new UnreachableException("The validator rejects any other result."),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return WithoutFindings(descriptor, RuleOutcome.Cancelled, "The analysis was cancelled.");
        }
        catch (Exception ex)
        {
            return WithoutFindings(descriptor, RuleOutcome.Failed, $"{ex.GetType().Name}: {ex.Message}") with { Error = ex };
        }

        state.Commit(context, links);
        var evidence = new OrderedDictionary<string, Evidence>(StringComparer.Ordinal);
        foreach ((string id, Evidence item) in context.AddedEvidence)
        {
            evidence.Add(id, item);
        }

        return new RuleCompleted(run, context.CreatedFindings, evidence);
    }

    private static RuleCompleted WithoutFindings(RuleDescriptor rule, RuleOutcome outcome, string message, OutcomeReason? reason = null) =>
        new(Entry(rule, outcome, message, reason), [], Empty);

    private static RuleRun Entry(RuleDescriptor rule, RuleOutcome outcome, string? message, OutcomeReason? reason = null) => new()
    {
        RuleId = rule.Id,
        Title = rule.Title,
        Problem = rule.Problem,
        Cost = rule.Cost,
        HelpUri = rule.HelpUri,
        Outcome = outcome,
        Message = message,
        ReasonCode = reason,
        FindingIds = [],
        EvidenceIds = [],
        Subjects = [],
    };

    private static AnalysisReport Report(
        DumpSummary dump,
        AnalysisStatus status,
        Verdict verdict,
        IReadOnlyList<Finding> findings,
        IReadOnlyList<CausalLink> links,
        IReadOnlyDictionary<string, Evidence> evidence,
        IReadOnlyList<RuleRun> runs,
        AnalysisTiming timing) => new()
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = status,
            Verdict = verdict,
            Findings = findings,
            Links = links,
            Evidence = evidence,
            Rules = runs,
            Timing = timing,
        };

    private double Elapsed(long started) => Math.Round(_time.GetElapsedTime(started).TotalMilliseconds, 3);
}
