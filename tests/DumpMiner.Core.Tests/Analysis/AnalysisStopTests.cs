// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Engine;

namespace DumpMiner.Tests.Analysis;

/// <summary>An analysis that a time limit, a crash or the caller ends early: what the rules are reported as.</summary>
public sealed class AnalysisStopTests
{
    private static readonly DumpSummary Dump =
        new("/dumps/app.dmp", DumpOS.Linux, "X64", [new RuntimeSummary(RuntimeKind.Core, "11.0.0", null, "libcoreclr.so", null, [], 3, 1 << 20, 1, true, false, null, null)]);

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Fact]
    public void A_time_limit_stops_the_running_rule_and_cancels_the_rest_with_its_reason()
    {
        var time = new ManualTime();
        var waiting = new FakeRule("DM0002", RuleCost.Stacks, (_, token) =>
        {
            time.Advance(Limit);
            token.ThrowIfCancellationRequested();
            return new RuledOut("unreachable");
        });
        FakeRule after = FakeRule.RulingOut("DM0003");

        AnalysisReport report = Completed(Run(new AnalysisRunner([FakeRule.RulingOut("DM0001"), waiting, after], time), new AnalysisOptions { TimeLimit = Limit }, TestContext.Current.CancellationToken, time));

        Assert.Equal(0, after.Calls);
        Assert.Equal(AnalysisStatus.Partial, report.Status);
        Assert.Equal(
            [
                (RuleOutcome.RuledOut, null, "Not here."),
                (RuleOutcome.Cancelled, OutcomeReason.TimeLimit, "The analysis ran past its time limit, so the check was stopped."),
                (RuleOutcome.Cancelled, OutcomeReason.TimeLimit, "The analysis ran past its time limit before the check started."),
            ],
            report.Rules.Select(r => (r.Outcome, r.ReasonCode, r.Message)));
        Assert.Equal(VerdictKind.Inconclusive, report.Verdict.Kind);
        Assert.Equal(
            "Inconclusive. The time limit stopped most checks: 2 of 3 checks did not finish, because the analysis ran past its time limit of 10 seconds. "
            + "Ruled out 1 of 3 checks. A longer time limit can check them.",
            report.Verdict.Text);
    }

    [Fact]
    public void A_rule_that_stops_only_when_the_host_cancels_after_the_limit_is_still_cut_off_by_the_limit()
    {
        var time = new ManualTime();
        using var host = new CancellationTokenSource();
        var ignoringTheLimit = new FakeRule("DM0001", RuleCost.Stacks, (_, token) =>
        {
            time.Advance(Limit);
            host.Cancel();
            token.ThrowIfCancellationRequested();
            return new RuledOut("unreachable");
        });

        AnalysisReport report = Completed(Run(new AnalysisRunner([ignoringTheLimit, FakeRule.RulingOut("DM0002")], time), new AnalysisOptions { TimeLimit = Limit }, host.Token, time));

        Assert.All(report.Rules, r => Assert.Equal((RuleOutcome.Cancelled, OutcomeReason.TimeLimit), (r.Outcome, r.ReasonCode)));
        Assert.Equal(VerdictKind.Inconclusive, report.Verdict.Kind);
    }

    [Fact]
    public void A_cancellation_the_caller_asked_for_gives_no_reason()
    {
        using var cancellation = new CancellationTokenSource();
        var cancelling = new FakeRule("DM0001", RuleCost.Stacks, (_, token) =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return new RuledOut("unreachable");
        });

        AnalysisReport report = Analyze([cancelling, FakeRule.RulingOut("DM0002")], new AnalysisOptions { TimeLimit = TimeSpan.FromMinutes(5) }, cancellation.Token);

        Assert.All(report.Rules, r => Assert.Equal((RuleOutcome.Cancelled, (OutcomeReason?)null), (r.Outcome, r.ReasonCode)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_time_limit_that_is_not_positive_is_refused(int milliseconds)
    {
        var runner = new AnalysisRunner([FakeRule.RulingOut("DM0001")]);

        Assert.Throws<ArgumentException>(() => runner.Run("/dumps/app.dmp", new AnalysisOptions { TimeLimit = TimeSpan.FromMilliseconds(milliseconds) }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_recorder_builds_the_runners_report_from_the_progress_an_engine_sends()
    {
        IRule[] rules = [FakeRule.Finding("DM0001"), FakeRule.RulingOut("DM0002"), FakeRule.Finding("DM0100", RuleCost.Heap)];
        var runner = new AnalysisRunner(rules);
        List<AnalysisUpdate> updates = Run(runner, new AnalysisOptions(), TestContext.Current.CancellationToken);
        AnalysisRecorder recorder = EngineProgress.Replay(runner.Record(Dump, new AnalysisOptions(), opening: TimeSpan.Zero), updates);

        Assert.Equal(EngineProgress.WithoutTimes(Completed(updates)), EngineProgress.WithoutTimes(recorder.Complete()));
    }

    [Fact]
    public void A_stop_keeps_the_rules_that_completed_and_reports_the_others_as_the_runner_would()
    {
        IRule[] rules = [FakeRule.Finding("DM0001"), FakeRule.RulingOut("DM0002"), FakeRule.RulingOut("DM0003"), FakeRule.RulingOut("DM0100", RuleCost.Heap)];
        var runner = new AnalysisRunner(rules);
        var options = new AnalysisOptions { MaxCost = RuleCost.Stacks };
        RuleCompleted first = Run(runner, options, TestContext.Current.CancellationToken).Select(u => u.Value).OfType<RuleCompleted>().First();
        AnalysisRecorder recorder = runner.Record(Dump, options, opening: TimeSpan.Zero);
        recorder.Add(first);

        AnalysisReport report = recorder.Stop(AnalysisStop.EngineCrashed("exit code 134"));

        Assert.Equal(
            [
                (RuleOutcome.Found, null),
                (RuleOutcome.Failed, OutcomeReason.EngineCrashed),
                (RuleOutcome.Cancelled, OutcomeReason.EngineCrashed),
                (RuleOutcome.Skipped, OutcomeReason.CostLimit),
            ],
            report.Rules.Select(r => (r.Outcome, r.ReasonCode)));
        Assert.Equal(
            "The analysis engine stopped while the check ran (exit code 134), usually because the runtime's DAC crashed on a damaged dump.",
            report.Rules[1].Message);
        Assert.Equal("The analysis engine stopped before the check started (exit code 134).", report.Rules[2].Message);
        Assert.Equal(first.Findings, report.Findings);
        Assert.Equal(first.Evidence.Keys, report.Evidence.Keys);
        Assert.Equal(AnalysisStatus.Partial, report.Status);
        Assert.Contains("2 of 4 checks did not finish, because the analysis engine stopped", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stop_before_any_rule_ran_reports_none_as_running()
    {
        var runner = new AnalysisRunner([FakeRule.RulingOut("DM0001"), FakeRule.RulingOut("DM0002")]);
        AnalysisRecorder recorder = runner.Record(Dump, new AnalysisOptions(), opening: TimeSpan.Zero);

        AnalysisReport report = recorder.Stop(AnalysisStop.TimeLimit(), ruleWasRunning: false);

        Assert.All(report.Rules, r => Assert.Equal("The analysis ran past its time limit before the check started.", r.Message));
    }

    [Fact]
    public void The_verdict_names_the_time_limit_as_it_was_set_not_the_part_left_after_opening_the_dump()
    {
        var runner = new AnalysisRunner([FakeRule.RulingOut("DM0001")]);
        var options = new AnalysisOptions { TimeLimit = TimeSpan.FromSeconds(1_742.4), StatedTimeLimit = TimeSpan.FromMinutes(30) };

        AnalysisReport report = runner.Record(Dump, options, opening: TimeSpan.Zero).Stop(AnalysisStop.TimeLimit(), ruleWasRunning: false);

        Assert.Contains("ran past its time limit of 30 minutes.", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_recorder_refuses_an_outcome_out_of_order()
    {
        var runner = new AnalysisRunner([FakeRule.RulingOut("DM0001"), FakeRule.RulingOut("DM0002")]);
        RuleCompleted second = Run(runner, new AnalysisOptions(), TestContext.Current.CancellationToken).Select(u => u.Value).OfType<RuleCompleted>().Last();
        AnalysisRecorder recorder = runner.Record(Dump, new AnalysisOptions(), opening: TimeSpan.Zero);

        var exception = Assert.Throws<InvalidOperationException>(() => recorder.Add(second));

        Assert.Equal("The next rule is DM0001, not DM0002.", exception.Message);
    }

    private static AnalysisReport Analyze(IRule[] rules, AnalysisOptions options, CancellationToken cancellationToken) =>
        Completed(Run(new AnalysisRunner(rules), options, cancellationToken));

    // The fake rules never read the runtime, so these tests need no dump.
    private static List<AnalysisUpdate> Run(AnalysisRunner runner, AnalysisOptions options, CancellationToken cancellationToken, TimeProvider? time = null) =>
        [.. runner.Execute(Dump, new AnalysisState(Dump, runtime: null!, cancellationToken), options, (time ?? TimeProvider.System).GetTimestamp(), 0, cancellationToken)];

    private static AnalysisReport Completed(IEnumerable<AnalysisUpdate> updates) =>
        Assert.IsType<AnalysisCompleted>(updates.Last().Value).Report;
}
