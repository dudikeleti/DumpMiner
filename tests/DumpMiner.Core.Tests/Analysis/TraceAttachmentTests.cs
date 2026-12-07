// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Analysis;

/// <summary>The traces the runner adds to the findings of a rule, from the activities current on the threads they name.</summary>
public sealed class TraceAttachmentTests
{
    private static readonly DumpSummary Dump =
        new("/dumps/app.dmp", DumpOS.Linux, "X64", [new RuntimeSummary(RuntimeKind.Core, "11.0.0", null, "libcoreclr.so", null, [], 3, 1 << 20, 1, true, false, null, null)]);

    [Fact]
    public void A_finding_gets_the_trace_of_each_thread_it_names_in_order_once_each()
    {
        var traces = Traces((4, 1), (5, 2), (6, 1), (7, 3));

        AnalysisReport report = Analyze(traces, Naming([Subject.Thread(4), Subject.Thread(5), Subject.Type("T")], groupThreads: [6, 7]));

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal([Subject.Thread(4), Subject.Thread(5), Subject.Type("T"), Subject.Trace(TraceId(1)), Subject.Trace(TraceId(2)), Subject.Trace(TraceId(3))], finding.Subjects);
        Assert.Equal([4, 5, 7], Activities(report, finding).Select(static a => a.Thread.ManagedThreadId));
    }

    [Fact]
    public void A_trace_the_finding_names_already_is_not_added_again()
    {
        AnalysisReport report = Analyze(Traces((4, 1)), Naming([Subject.Thread(4), Subject.Trace(TraceId(1))]));

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal([Subject.Thread(4), Subject.Trace(TraceId(1))], finding.Subjects);
        Assert.Empty(Activities(report, finding));
    }

    [Fact]
    public void A_finding_gets_the_traces_of_its_first_threads_up_to_the_limit()
    {
        int[] threads = [.. Enumerable.Range(1, RuleContext.MaxTraces + 4)];

        Finding finding = Assert.Single(Analyze(Traces([.. threads.Select(static t => (t, t))]), Naming([], groupThreads: threads)).Findings);

        Assert.Equal(threads.Take(RuleContext.MaxTraces).Select(static t => Subject.Trace(TraceId(t))), finding.Subjects);
    }

    [Fact]
    public void The_traces_a_finding_names_already_count_toward_the_limit()
    {
        int[] threads = [.. Enumerable.Range(1, RuleContext.MaxTraces + 4)];
        Subject named = Subject.Trace(TraceId(100));

        Finding finding = Assert.Single(Analyze(Traces([.. threads.Select(static t => (t, t))]), Naming([named], groupThreads: threads)).Findings);

        Assert.Equal([named, .. threads.Take(RuleContext.MaxTraces - 1).Select(static t => Subject.Trace(TraceId(t)))], finding.Subjects);
    }

    [Fact]
    public void Findings_that_name_one_thread_cite_one_activity()
    {
        var traces = Traces((4, 1));

        AnalysisReport report = Analyze(traces, Naming([Subject.Thread(4)], "DM0001", findings: 2), Naming([Subject.Thread(4)], "DM0002"));

        Assert.Equal(3, report.Findings.Count);
        Assert.Single(report.Findings.Select(static f => f.EvidenceIds[^1]).Distinct());
        Assert.Single(report.Evidence.Values.OfType<ActivityEvidence>());
    }

    [Fact]
    public void Activities_are_read_only_for_findings_that_name_a_thread()
    {
        int reads = 0;
        var ruledOut = new FakeRule("DM0002", RuleCost.Stacks, (_, _) => new RuledOut("Not here.") { Subjects = [Subject.Thread(4)] });

        AnalysisReport report = Analyze(
            () =>
            {
                reads++;
                return new ThreadTraces(new Dictionary<int, ActivityEvidence>());
            },
            FakeRule.Finding("DM0001"),
            ruledOut);

        Assert.Equal(0, reads);
        Assert.Equal([Subject.Type("T")], Assert.Single(report.Findings).Subjects);
    }

    [Fact]
    public void Findings_stay_as_they_are_when_the_activities_cannot_be_read()
    {
        AnalysisReport report = Analyze(() => throw new InvalidOperationException("unreadable"), Naming([Subject.Thread(4)]));

        Assert.Equal(RuleOutcome.Found, Assert.Single(report.Rules).Outcome);
        Assert.Equal([Subject.Thread(4)], Assert.Single(report.Findings).Subjects);
    }

    [Fact]
    public void A_rule_that_found_its_problem_keeps_its_findings_when_the_analysis_stops_while_activities_are_read()
    {
        using var cancellation = new CancellationTokenSource();
        var later = FakeRule.RulingOut("DM0002");

        AnalysisReport report = Analyze(
            () =>
            {
                cancellation.Cancel();
                cancellation.Token.ThrowIfCancellationRequested();
                return null!;
            },
            cancellation.Token,
            Naming([Subject.Thread(4)]),
            later);

        Assert.Equal([RuleOutcome.Found, RuleOutcome.Cancelled], report.Rules.Select(static r => r.Outcome));
        Assert.Equal([Subject.Thread(4)], Assert.Single(report.Findings).Subjects);
        Assert.Equal(0, later.Calls);
    }

    private static string TraceId(int n) => n.ToString("x32", CultureInfo.InvariantCulture);

    private static Func<ThreadTraces> Traces(params (int Thread, int Trace)[] activities) => () => new ThreadTraces(activities.ToDictionary(
        static a => a.Thread,
        static a => new ActivityEvidence
        {
            Title = $"Trace {TraceId(a.Trace)}: the activity current on thread {a.Thread}",
            TraceId = TraceId(a.Trace),
            SpanId = "00f067aa0ba902b7",
            Thread = new ThreadRef { ManagedThreadId = a.Thread, OSThreadId = (uint)(1000 + a.Thread) },
        }));

    /// <summary>A rule whose findings name <paramref name="subjects"/>, and cite a thread group of <paramref name="groupThreads"/> when given.</summary>
    private static FakeRule Naming(Subject[] subjects, string id = "DM0001", int findings = 1, int[]? groupThreads = null) =>
        new(id, RuleCost.Stacks, (context, _) =>
        {
            List<string> evidence = [];
            if (groupThreads is not null)
            {
                evidence.Add(context.AddEvidence(new ThreadGroupEvidence
                {
                    Title = "threads with one stack",
                    StackSignature = "0123456789abcdef",
                    Threads = [.. groupThreads.Select(static t => new ThreadRef { ManagedThreadId = t, OSThreadId = (uint)(1000 + t) })],
                    Frames = [],
                    FrameCount = 0,
                    FrameCountIsLowerBound = false,
                }));
            }

            return new Detected([.. Enumerable.Range(0, findings).Select(_ =>
                context.CreateFinding(FindingRole.Cause, Severity.High, Confidence.High, [new MessageArgument { Text = id }], subjects, evidence))]);
        });

    private static IEnumerable<ActivityEvidence> Activities(AnalysisReport report, Finding finding) =>
        finding.EvidenceIds.Select(e => report.Evidence[e]).OfType<ActivityEvidence>();

    private static AnalysisReport Analyze(Func<ThreadTraces> traces, params IRule[] rules) => Analyze(traces, TestContext.Current.CancellationToken, rules);

    private static AnalysisReport Analyze(Func<ThreadTraces> traces, CancellationToken cancellationToken, params IRule[] rules)
    {
        var state = new AnalysisState(Dump, runtime: null!, synchronizationContexts: null, cancellationToken, traces);
        var updates = new AnalysisRunner(rules).Execute(Dump, state, new AnalysisOptions(), TimeProvider.System.GetTimestamp(), 0, cancellationToken);
        return Assert.IsType<AnalysisCompleted>(updates.Last().Value).Report;
    }
}
