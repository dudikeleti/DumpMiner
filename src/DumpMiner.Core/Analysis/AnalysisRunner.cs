// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using DumpMiner.Dumps;
using DumpMiner.Rules;

namespace DumpMiner.Analysis;

/// <summary>
/// Runs rules on a dump: cheaper rules first, one at a time, in ID order within a cost, so IDs in the report are
/// deterministic. A rule that throws is reported as failed and the others still run; one that runs out of memory has
/// the reason <see cref="OutcomeReason.ResourceLimit"/>. A rule that rules its problem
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
    /// <exception cref="TimeoutException">Opening the dump took longer than <see cref="AnalysisOptions.TimeLimit"/>.</exception>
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
    /// <see cref="OperationCanceledException"/> from there too, and <see cref="AnalysisOptions.TimeLimit"/> passing
    /// throws <see cref="TimeoutException"/>; later, either ends the analysis with a partial report.
    /// </summary>
    /// <exception cref="ArgumentException"><see cref="AnalysisOptions.RuleIds"/> names an unknown rule, or <see cref="AnalysisOptions.TimeLimit"/> is not positive.</exception>
    public IEnumerable<AnalysisUpdate> Run(string dumpPath, AnalysisOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(dumpPath);
        options ??= new AnalysisOptions();
        CheckOptions(options);
        return OpenAndRun(dumpPath, options, cancellationToken);
    }

    /// <summary>
    /// Analyses a dump that is already open, for example one an engine keeps open between requests, and reports
    /// progress as <see cref="Run(string, AnalysisOptions?, CancellationToken)"/> does, without its
    /// <see cref="DumpOpened"/>. <see cref="AnalysisOptions.Dump"/> is not used, and the report's open time is 0.
    /// Cancellation, or <see cref="AnalysisOptions.TimeLimit"/> passing, ends the analysis with a partial report.
    /// </summary>
    /// <exception cref="ArgumentException"><see cref="AnalysisOptions.RuleIds"/> names an unknown rule, or <see cref="AnalysisOptions.TimeLimit"/> is not positive.</exception>
    public IEnumerable<AnalysisUpdate> Run(DumpSession session, AnalysisOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        options ??= new AnalysisOptions();
        CheckOptions(options);
        return RunOn(session, heap: null, options, cancellationToken);
    }

    /// <summary>
    /// As <see cref="Run(DumpSession, AnalysisOptions?, CancellationToken)"/>, taking the marked heap and its dominators
    /// from <paramref name="heap"/>, which an engine keeps for the requests that follow the analysis.
    /// </summary>
    /// <exception cref="ArgumentException"><see cref="AnalysisOptions.RuleIds"/> names an unknown rule, or <see cref="AnalysisOptions.TimeLimit"/> is not positive.</exception>
    internal IEnumerable<AnalysisUpdate> Run(DumpSession session, HeapMeasurements heap, AnalysisOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(heap);
        CheckOptions(options);
        return RunOn(session, heap, options, cancellationToken);
    }

    /// <summary>
    /// Starts recording an analysis that runs elsewhere, such as in an engine process, so that a host can build the
    /// report from the rules that completed if the analysis ends early. The recorder assigns the rules of
    /// <paramref name="options"/> that did not complete the outcomes this runner would have given them.
    /// </summary>
    /// <param name="dump">The dump the analysis runs on.</param>
    /// <param name="options">The options the analysis runs with.</param>
    /// <param name="opening">How long opening the dump took; the report's times count from when it started.</param>
    /// <exception cref="ArgumentException"><see cref="AnalysisOptions.RuleIds"/> names an unknown rule, or <see cref="AnalysisOptions.TimeLimit"/> is not positive.</exception>
    public AnalysisRecorder Record(DumpSummary dump, AnalysisOptions options, TimeSpan opening)
    {
        ArgumentNullException.ThrowIfNull(dump);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(opening, TimeSpan.Zero);
        CheckOptions(options);
        long openingStarted = _time.GetTimestamp() - (long)(opening.TotalSeconds * _time.TimestampFrequency);
        return new AnalysisRecorder(dump, Selected(options), options, _time, openingStarted, Math.Round(opening.TotalMilliseconds, 3));
    }

    private void CheckOptions(AnalysisOptions options)
    {
        if (options.RuleIds?.FirstOrDefault(id => !_rules.Any(r => r.Descriptor.Id == id)) is { } unknown)
        {
            throw new ArgumentException($"There is no rule {unknown}.", nameof(options));
        }

        if (options.TimeLimit is { } limit && (limit <= TimeSpan.Zero || limit > AnalysisOptions.MaxTimeLimit))
        {
            throw new ArgumentException($"The time limit must be positive and at most {AnalysisOptions.MaxTimeLimit}.", nameof(options));
        }
    }

    private List<IRule> Selected(AnalysisOptions options) =>
        options.RuleIds is { } ids ? [.. _rules.Where(r => ids.Contains(r.Descriptor.Id))] : [.. _rules];

    private IEnumerable<AnalysisUpdate> RunOn(DumpSession session, HeapMeasurements? heap, AnalysisOptions options, CancellationToken cancellationToken)
    {
        using var deadline = new AnalysisDeadline(options.TimeLimit, _time, cancellationToken);
        using AnalysisState? state = session.Runtime is not { } runtime ? null
            : heap is null ? new AnalysisState(session.Summary, runtime, deadline.Token) { MemoryMap = session.MemoryMap, Session = session, MaxCost = options.MaxCost }
            : new AnalysisState(session.Summary, runtime, heap, deadline.Token) { MemoryMap = session.MemoryMap, Session = session, MaxCost = options.MaxCost };
        foreach (AnalysisUpdate update in Execute(session.Summary, state, options, _time.GetTimestamp(), openMs: 0, deadline))
        {
            yield return update;
        }
    }

    internal IEnumerable<AnalysisUpdate> Execute(DumpSummary dump, AnalysisState? state, AnalysisOptions options, long started, double openMs, CancellationToken cancellationToken)
    {
        using var deadline = new AnalysisDeadline(options.TimeLimit, _time, cancellationToken);
        foreach (AnalysisUpdate update in Execute(dump, state, options, started, openMs, deadline))
        {
            yield return update;
        }
    }

    private IEnumerable<AnalysisUpdate> Execute(DumpSummary dump, AnalysisState? state, AnalysisOptions options, long started, double openMs, AnalysisDeadline deadline)
    {
        var recorder = new AnalysisRecorder(dump, Selected(options), options, _time, started, openMs);
        while (recorder.Next is { } rule)
        {
            RuleCompleted completed;
            if (recorder.Unevaluated(rule.Descriptor) is { } unevaluated)
            {
                completed = unevaluated;
            }
            else if (deadline.Token.IsCancellationRequested)
            {
                completed = deadline.Stop.Of(rule.Descriptor, running: false);
            }
            else
            {
                long ruleStarted = _time.GetTimestamp();
                completed = Evaluate(rule, state ?? throw new UnreachableException("A dump with a runtime has an analysis state."), deadline) with { Ms = Elapsed(ruleStarted) };
            }

            StageCompleted? stage = recorder.Add(completed);
            yield return completed;
            if (stage is not null)
            {
                yield return stage;
            }
        }

        AnalysisReport report = recorder.Complete();
        yield return new AnalysisCompleted(state?.Session is { } session ? report with { Dump = report.Dump with { SymbolNotes = session.SymbolNotes } } : report);
    }

    private IEnumerable<AnalysisUpdate> OpenAndRun(string dumpPath, AnalysisOptions options, CancellationToken cancellationToken)
    {
        long started = _time.GetTimestamp();
        using var deadline = new AnalysisDeadline(options.TimeLimit, _time, cancellationToken);
        using DumpSession session = Open(dumpPath, options.Dump, deadline);
        double openMs = Elapsed(started);
        yield return new DumpOpened(session.Summary);

        using AnalysisState? state = session.Runtime is { } runtime ? new AnalysisState(session.Summary, runtime, deadline.Token) { MemoryMap = session.MemoryMap, Session = session, MaxCost = options.MaxCost } : null;
        foreach (AnalysisUpdate update in Execute(session.Summary, state, options, started, openMs, deadline))
        {
            yield return update;
        }
    }

    private static DumpSession Open(string dumpPath, DumpOpenOptions options, AnalysisDeadline deadline)
    {
        try
        {
            return DumpSession.Open(dumpPath, options, deadline.Token);
        }
        catch (OperationCanceledException ex) when (deadline.LimitPassed)
        {
            throw new TimeoutException($"Opening the dump took longer than the time limit of {deadline.Limit!.Value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s.", ex);
        }
    }

    private static RuleCompleted Evaluate(IRule rule, AnalysisState state, AnalysisDeadline deadline)
    {
        RuleDescriptor descriptor = rule.Descriptor;
        var context = new RuleContext(state, descriptor);
        RuleRun run;
        IReadOnlyList<CausalLink> links;
        try
        {
            RuleResult result = rule.Evaluate(context, deadline.Token);
            if (RuleOutputValidator.Validate(result, context, state) is { } error)
            {
                return AnalysisRecorder.WithoutFindings(descriptor, RuleOutcome.Failed, $"The check returned an invalid result: {error}");
            }

            (run, links) = result.Value switch
            {
                Detected detected => (AnalysisRecorder.Entry(descriptor, RuleOutcome.Found, detected.Note, exactMessage: detected.ExactNote) with { FindingIds = [.. detected.Findings.Select(f => f.Id), .. detected.ReportedBy] }, detected.Links),
                RuledOut ruledOut when state.Shortfall(descriptor, ruledOut.RestsOnObjects) is var (code, why) =>
                    (AnalysisRecorder.Entry(
                        descriptor,
                        RuleOutcome.Inconclusive,
                        $"{ruledOut.Reason} This does not rule the problem out, because {why}.",
                        code,
                        ruledOut.ExactReason is { } exact ? $"{exact} This does not rule the problem out, because {why}." : null) with
                    { EvidenceIds = ruledOut.EvidenceIds, Subjects = ruledOut.Subjects }, []),
                RuledOut ruledOut => (AnalysisRecorder.Entry(descriptor, RuleOutcome.RuledOut, ruledOut.Reason, exactMessage: ruledOut.ExactReason) with { Notable = ruledOut.Notable, EvidenceIds = ruledOut.EvidenceIds, Subjects = ruledOut.Subjects }, []),
                NotApplicable notApplicable => (AnalysisRecorder.Entry(descriptor, RuleOutcome.NotApplicable, notApplicable.Reason), []),
                Inconclusive inconclusive => (AnalysisRecorder.Entry(descriptor, RuleOutcome.Inconclusive, inconclusive.Reason, inconclusive.Code, inconclusive.ExactReason) with { EvidenceIds = inconclusive.EvidenceIds }, []),
                _ => throw new UnreachableException("The validator rejects any other result."),
            };

            if (run.Outcome == RuleOutcome.Found)
            {
                AttachTraces(context, deadline);
            }
        }
        catch (OperationCanceledException) when (deadline.Token.IsCancellationRequested)
        {
            return deadline.Stop.Of(descriptor, running: true);
        }
        catch (Exception ex) when (OutOfResources.What(ex) is { } what)
        {
            return AnalysisRecorder.WithoutFindings(descriptor, RuleOutcome.Failed, OutOfResources.RuleMessage(what), OutcomeReason.ResourceLimit) with { Error = ex };
        }
        catch (Exception ex) when (state.Shortfall(descriptor) is (OutcomeReason.DumpDamaged, var why))
        {
            Console.Error.WriteLine("RULEEX " + ex.ToString().ReplaceLineEndings(" | "));
            return AnalysisRecorder.WithoutFindings(descriptor, RuleOutcome.Inconclusive, $"The check could not go on, because {why}.", OutcomeReason.DumpDamaged) with { Error = ex };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("RULEEX " + ex.ToString().ReplaceLineEndings(" | "));
            return AnalysisRecorder.WithoutFindings(descriptor, RuleOutcome.Failed, $"{ex.GetType().Name}: {ex.Message}") with { Error = ex };
        }

        state.Commit(context, links);
        var evidence = new OrderedDictionary<string, Evidence>(StringComparer.Ordinal);
        foreach ((string id, Evidence item) in context.AddedEvidence)
        {
            evidence.Add(id, item);
        }

        return new RuleCompleted(run, context.CreatedFindings, evidence) { Links = links };
    }

    /// <summary>
    /// Adds the traces of the threads the rule's findings name. The traces only add context, so the findings stay as
    /// they are, without traces, when the dump's activities cannot be read or the analysis stops while they are read.
    /// </summary>
    private static void AttachTraces(RuleContext context, AnalysisDeadline deadline)
    {
        try
        {
            context.AttachTraces();
        }
        catch (OperationCanceledException) when (deadline.Token.IsCancellationRequested)
        {
            // The rule completed; the next one sees that the analysis stopped.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An unreadable dump structure: the findings keep their own subjects and evidence.
        }
    }

    private double Elapsed(long started) => Math.Round(_time.GetElapsedTime(started).TotalMilliseconds, 3);
}
