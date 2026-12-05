// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Analysis;

public sealed class AnalysisRunnerTests
{
    private static readonly DumpSummary Dump = new("/dumps/app.dmp", DumpOS.Linux, "X64", []);

    [Fact]
    public void Runs_cheaper_rules_first_then_by_id()
    {
        var report = Analyze([FakeRule.RulingOut("DM0002", RuleCost.Heap), FakeRule.RulingOut("DM0003"), FakeRule.RulingOut("DM0001")]);

        Assert.Equal(["DM0001", "DM0003", "DM0002"], report.Rules.Select(r => r.RuleId));
    }

    [Fact]
    public void Publishes_a_verdict_when_each_cost_stage_completes()
    {
        var updates = Run([FakeRule.Finding("DM0001"), FakeRule.RulingOut("DM0002", RuleCost.Heap)]);

        Assert.Collection(
            updates,
            u => Assert.IsType<RuleCompleted>(u.Value),
            u => Assert.Equal((RuleCost.Stacks, VerdictKind.Diagnosed), Assert.IsType<StageCompleted>(u.Value) is var stage ? (stage.Cost, stage.Verdict.Kind) : default),
            u => Assert.IsType<RuleCompleted>(u.Value),
            u => Assert.Equal(RuleCost.Heap, Assert.IsType<StageCompleted>(u.Value).Cost),
            u => Assert.IsType<AnalysisCompleted>(u.Value));
    }

    [Fact]
    public void Failing_rule_is_reported_and_the_others_still_run()
    {
        var after = FakeRule.RulingOut("DM0002");

        var report = Analyze([new FakeRule("DM0001", RuleCost.Stacks, (_, _) => throw new InvalidOperationException("boom")), after]);

        RuleRun failed = report.Rules[0];
        Assert.Equal(RuleOutcome.Failed, failed.Outcome);
        Assert.Equal("InvalidOperationException: boom", failed.Message);
        Assert.Equal(1, after.Calls);
        Assert.Equal(AnalysisStatus.Partial, report.Status);
    }

    [Fact]
    public void Rules_above_the_cost_limit_are_skipped_and_unselected_rules_are_left_out()
    {
        var heap = FakeRule.RulingOut("DM0002", RuleCost.Heap);
        var unselected = FakeRule.RulingOut("DM0003");

        var updates = Run([FakeRule.RulingOut("DM0001"), heap, unselected], new AnalysisOptions { MaxCost = RuleCost.Stacks, RuleIds = new HashSet<string> { "DM0001", "DM0002" } }, TestContext.Current.CancellationToken);
        var report = Completed(updates);

        Assert.Equal([("DM0001", RuleOutcome.RuledOut), ("DM0002", RuleOutcome.Skipped)], report.Rules.Select(r => (r.RuleId, r.Outcome)));
        Assert.Equal(0, heap.Calls + unselected.Calls);
        Assert.Equal(AnalysisStatus.Complete, report.Status);
        Assert.Equal(RuleCost.Stacks, Assert.Single(updates.Select(u => u.Value).OfType<StageCompleted>()).Cost);
        Assert.Equal(["DM0001"], report.Timing.RuleMs.Keys);
    }

    [Fact]
    public void Rule_times_are_measured_with_the_time_provider()
    {
        var time = new ManualTime();
        var slow = new FakeRule("DM0001", RuleCost.Stacks, (_, _) =>
        {
            time.Advance(TimeSpan.FromMilliseconds(12.5));
            return new RuledOut("Not here.");
        });

        var report = Completed(new AnalysisRunner([slow], time).Execute(Dump, new AnalysisState(Dump, null!, default), new AnalysisOptions(), time.GetTimestamp(), 3, TestContext.Current.CancellationToken));

        Assert.Equal(12.5, report.Timing.RuleMs["DM0001"]);
        Assert.Equal((3, 12.5, null, 12.5), (report.Timing.OpenMs, report.Timing.FirstVerdictMs, report.Timing.FirstFindingMs, report.Timing.TotalMs));
    }

    [Fact]
    public void Cancellation_ends_with_a_partial_report()
    {
        using var cancellation = new CancellationTokenSource();
        var cancelling = new FakeRule("DM0001", RuleCost.Stacks, (_, token) =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return new RuledOut("unreachable");
        });
        var later = FakeRule.RulingOut("DM0002");

        var report = Completed(Run([cancelling, later], new AnalysisOptions(), cancellation.Token));

        Assert.Equal([RuleOutcome.Cancelled, RuleOutcome.Cancelled], report.Rules.Select(r => r.Outcome));
        Assert.Equal(0, later.Calls);
        Assert.Equal(AnalysisStatus.Partial, report.Status);
        Assert.Null(report.Timing.FirstVerdictMs);
        Assert.Equal(["DM0001"], report.Timing.RuleMs.Keys);
    }

    [Fact]
    public void Evidence_and_findings_get_sequential_ids_and_shared_evidence_keeps_its_id()
    {
        var shared = new CounterEvidence { Title = "shared", Name = "shared", Value = 1, Unit = CounterUnit.Count };
        RuleResult Cite(RuleContext context)
        {
            string own = context.AddEvidence(new CounterEvidence { Title = "own", Name = "own", Value = 2, Unit = CounterUnit.Count });
            string common = context.AddEvidence(shared);
            return new Detected([context.CreateFinding(FindingRole.Info, Severity.Info, Confidence.High, [new MessageArgument { Text = "x" }], [], [own, common])]);
        }

        var report = Analyze([new FakeRule("DM0001", RuleCost.Stacks, (c, _) => Cite(c)), new FakeRule("DM0002", RuleCost.Stacks, (c, _) => Cite(c))]);

        Assert.Equal(["F1", "F2"], report.Findings.Select(f => f.Id));
        Assert.Equal(["E1", "E2"], report.Findings[0].EvidenceIds);
        Assert.Equal(["E3", "E2"], report.Findings[1].EvidenceIds);
        Assert.Equal(["E1", "E2", "E3"], report.Evidence.Keys);
    }

    [Fact]
    public void Later_rule_can_link_to_an_earlier_finding()
    {
        var symptom = new FakeRule("DM0002", RuleCost.Stacks, (context, _) =>
        {
            Finding finding = context.CreateFinding(FindingRole.Symptom, Severity.Medium, Confidence.High, [new MessageArgument { Text = "x" }], [], []);
            return new Detected([finding]) { Links = [new CausalLink { From = context.PriorFindings[0].Id, To = finding.Id, Relation = CausalRelation.Causes }] };
        });

        var report = Analyze([FakeRule.Finding("DM0001"), symptom]);

        var link = Assert.Single(report.Links);
        Assert.Equal(("F1", "F2"), (link.From, link.To));
    }

    [Fact]
    public void Ids_of_a_failed_rule_are_reused_so_the_sequence_has_no_gaps()
    {
        var failing = new FakeRule("DM0001", RuleCost.Stacks, (context, _) =>
        {
            context.AddEvidence(new CounterEvidence { Title = "lost", Name = "lost", Value = 0, Unit = CounterUnit.Count });
            context.CreateFinding(FindingRole.Info, Severity.Info, Confidence.Low, [new MessageArgument { Text = "x" }], [], []);
            throw new InvalidOperationException("boom");
        });

        var report = Analyze([failing, FakeRule.Finding("DM0002")]);

        Assert.Equal(["F1"], report.Findings.Select(f => f.Id));
        Assert.Equal(["E1"], report.Evidence.Keys);
    }

    public static TheoryData<string, Func<RuleContext, RuleResult>> InvalidResults => new()
    {
        { "no result", _ => default },
        { "no findings", _ => new Detected([]) },
        { "null findings", _ => new Detected(null!) },
        { "null links", context => new Detected([NewFinding(context)]) { Links = null! } },
        { "null link", context => new Detected([NewFinding(context)]) { Links = [null!] } },
        { "null evidence list", _ => new RuledOut("nothing") { EvidenceIds = null! } },
        { "null subject", _ => new RuledOut("nothing") { Subjects = [null!] } },
        {
            "null where the format requires a value",
            context =>
            {
                string evidence = context.AddEvidence(new CounterEvidence { Title = null!, Name = "n", Value = 0, Unit = CounterUnit.Count });
                return new RuledOut("nothing") { EvidenceIds = [evidence] };
            }
        },
        { "blank reason", _ => new RuledOut(" ") },
        { "blank not-applicable reason", _ => new NotApplicable("") },
        {
            "finding created but not returned",
            context =>
            {
                Finding kept = NewFinding(context);
                NewFinding(context);
                return new Detected([kept]);
            }
        },
        {
            "finding created then ruled out",
            context =>
            {
                NewFinding(context);
                return new RuledOut("nothing");
            }
        },
        {
            "same finding twice",
            context =>
            {
                Finding finding = NewFinding(context);
                return new Detected([finding, finding]);
            }
        },
        {
            "findings out of order",
            context =>
            {
                Finding first = NewFinding(context);
                return new Detected([NewFinding(context), first]);
            }
        },
        { "finding not from the context", context => new Detected([NewFinding(context) with { Id = "F99" }]) },
        {
            "unknown evidence",
            context => new Detected([context.CreateFinding(FindingRole.Info, Severity.Info, Confidence.Low, [new MessageArgument { Text = "x" }], [], ["E42"])])
        },
        {
            "uncited evidence",
            context =>
            {
                context.AddEvidence(new CounterEvidence { Title = "unused", Name = "unused", Value = 0, Unit = CounterUnit.Count });
                return new RuledOut("nothing");
            }
        },
        {
            "link to an unknown finding",
            context =>
            {
                Finding finding = NewFinding(context);
                return new Detected([finding]) { Links = [new CausalLink { From = finding.Id, To = "F42", Relation = CausalRelation.Causes }] };
            }
        },
    };

    [Theory]
    [MemberData(nameof(InvalidResults))]
    public void Invalid_rule_output_fails_the_rule_and_leaves_the_report_consistent(string _, Func<RuleContext, RuleResult> result)
    {
        var report = Analyze([new FakeRule("DM0001", RuleCost.Stacks, (context, _) => result(context))]);

        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal(RuleOutcome.Failed, run.Outcome);
        Assert.StartsWith("The rule returned an invalid result", run.Message, StringComparison.Ordinal);
        Assert.Empty(report.Findings);
        Assert.Empty(report.Evidence);
    }

    [Fact]
    public void Without_a_runtime_nothing_is_analysed()
    {
        var runner = new AnalysisRunner([FakeRule.RulingOut("DM0001")]);
        var failedDump = Dump with { Runtimes = [new RuntimeSummary(RuntimeKind.Core, null, "libcoreclr.so", null, [], null, null, null, null, null, "No DAC was found.", RuntimeOpenError.DacNotFound)] };

        var report = Completed(runner.Execute(failedDump, state: null, new AnalysisOptions(), TimeProvider.System.GetTimestamp(), 0, TestContext.Current.CancellationToken));

        Assert.Equal(AnalysisStatus.Failed, report.Status);
        Assert.Equal(VerdictKind.NotAnalyzed, report.Verdict.Kind);
        Assert.Equal("The dump could not be analysed: no .NET runtime in it could be opened (No DAC was found).", report.Verdict.Text);
        Assert.Equal(RuleOutcome.Skipped, Assert.Single(report.Rules).Outcome);
    }

    [Fact]
    public void A_runtime_that_could_not_be_opened_makes_the_report_partial()
    {
        var dump = Dump with
        {
            Runtimes =
            [
                new RuntimeSummary(RuntimeKind.Core, "11.0.0", "libcoreclr.so", null, [], 3, 0, 1, true, false, null, null),
                new RuntimeSummary(RuntimeKind.Core, null, "other/libcoreclr.so", null, [], null, null, null, null, null, "No DAC was found.", RuntimeOpenError.DacNotFound),
            ],
        };
        var runner = new AnalysisRunner([FakeRule.RulingOut("DM0001")]);

        var report = Completed(runner.Execute(dump, new AnalysisState(dump, null!, default), new AnalysisOptions(), TimeProvider.System.GetTimestamp(), 0, TestContext.Current.CancellationToken));

        Assert.Equal((AnalysisStatus.Partial, RuleOutcome.RuledOut), (report.Status, Assert.Single(report.Rules).Outcome));
    }

    [Fact]
    public void A_failed_rule_keeps_its_exception_for_diagnostics()
    {
        var boom = new InvalidOperationException("boom");

        var completed = Run([new FakeRule("DM0001", RuleCost.Stacks, (_, _) => throw boom)]).Select(u => u.Value).OfType<RuleCompleted>().Single();

        Assert.Same(boom, completed.Error);
    }

    [Fact]
    public void Rule_ids_must_be_unique_and_known()
    {
        Assert.Throws<ArgumentException>(() => new AnalysisRunner([FakeRule.RulingOut("DM0001"), FakeRule.RulingOut("DM0001")]));
        Assert.Throws<ArgumentException>(() => new AnalysisRunner([FakeRule.RulingOut("DM0001")]).Run("x.dmp", new AnalysisOptions { RuleIds = new HashSet<string> { "DM0009" } }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Descriptor_rejects_malformed_ids_and_problem_names()
    {
        Assert.Throws<ArgumentException>(() => new FakeRule("DM1", RuleCost.Stacks, (_, _) => new RuledOut("x")));
        Assert.Throws<ArgumentException>(() => FakeRule.RulingOut("DM0001").Descriptor with { Problem = "Deadlock" });
    }

    [Fact]
    public void Finding_message_is_rendered_from_the_template_and_checks_the_argument_count()
    {
        Finding? created = null;
        var rule = new FakeRule("DM0001", RuleCost.Stacks, (context, _) =>
        {
            Assert.Throws<ArgumentException>(() => context.CreateFinding(FindingRole.Info, Severity.Info, Confidence.Low, [], [], []));
            created = context.CreateFinding(FindingRole.Info, Severity.Info, Confidence.Low, [new MessageArgument { Text = "thread 4" }], [], []);
            return new Detected([created]);
        });

        Analyze([rule]);

        Assert.Equal("Problem with thread 4.", created!.Message.Text);
        Assert.Equal(("DM0001", "fake-problem"), (created.RuleId, created.Problem));
    }

    private static Finding NewFinding(RuleContext context) =>
        context.CreateFinding(FindingRole.Info, Severity.Info, Confidence.Low, [new MessageArgument { Text = "x" }], [], []);

    private static AnalysisReport Analyze(IRule[] rules, AnalysisOptions? options = null) =>
        Completed(Run(rules, options ?? new AnalysisOptions(), TestContext.Current.CancellationToken));

    private static List<AnalysisUpdate> Run(IRule[] rules) => Run(rules, new AnalysisOptions(), TestContext.Current.CancellationToken);

    private static List<AnalysisUpdate> Run(IRule[] rules, AnalysisOptions options, CancellationToken cancellationToken)
    {
        var runner = new AnalysisRunner(rules);

        // The fake rules never read the runtime, so these tests need no dump.
        var state = new AnalysisState(Dump, runtime: null!, cancellationToken);
        return [.. runner.Execute(Dump, state, options, TimeProvider.System.GetTimestamp(), 0, cancellationToken)];
    }

    private static AnalysisReport Completed(IEnumerable<AnalysisUpdate> updates) =>
        Assert.IsType<AnalysisCompleted>(updates.Last().Value).Report;
}
