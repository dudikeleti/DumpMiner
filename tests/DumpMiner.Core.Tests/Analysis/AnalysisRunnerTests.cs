// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Analysis;

public sealed class AnalysisRunnerTests
{
    private static readonly DumpSummary Dump = WithHeap(1, true);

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
    public void A_rule_that_runs_out_of_memory_failed_on_a_resource_limit_and_the_verdict_says_so()
    {
        var after = FakeRule.RulingOut("DM0002");

        var report = Analyze([new FakeRule("DM0001", RuleCost.Stacks, (_, _) => throw new InsufficientMemoryException("No room.")), after]);

        RuleRun failed = report.Rules[0];
        Assert.Equal((RuleOutcome.Failed, OutcomeReason.ResourceLimit), (failed.Outcome, failed.ReasonCode));
        Assert.Equal("DumpMiner ran out of memory while it ran this rule.", failed.Message);
        Assert.Equal(1, after.Calls);
        Assert.Equal(
            "Inconclusive. No known problem was found, but 1 of 2 checks did not finish, because DumpMiner ran out of memory while they ran. "
            + "Ruled out 1 of 2 checks. This is a limit, not a bug: analysing the dump on a machine with more memory can check them.",
            report.Verdict.Text);
        Assert.DoesNotContain("failed", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rule_that_runs_out_of_stack_space_failed_on_a_resource_limit()
    {
        var report = Analyze([new FakeRule("DM0001", RuleCost.Stacks, (_, _) => throw new InsufficientExecutionStackException())]);

        Assert.Equal((OutcomeReason.ResourceLimit, "DumpMiner ran out of stack space while it ran this rule."), (report.Rules[0].ReasonCode, report.Rules[0].Message));
        Assert.Contains("because DumpMiner ran out of stack space while they ran", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_read_past_the_end_of_a_cut_short_dump_is_no_resource_limit()
    {
        // ClrMD's memory-mapped reader reports such a read as running out of memory, with the read's error inside.
        var report = Analyze([new FakeRule("DM0001", RuleCost.Stacks, (_, _) => throw new InsufficientMemoryException("Read failed.", new IOException("Past the end.")))]);

        Assert.Equal((RuleOutcome.Failed, null), (report.Rules[0].Outcome, report.Rules[0].ReasonCode));
        Assert.Contains("1 of 1 checks failed (DM0001)", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Rules_above_the_cost_limit_are_skipped_and_unselected_rules_are_left_out()
    {
        var heap = FakeRule.RulingOut("DM0002", RuleCost.Heap);
        var unselected = FakeRule.RulingOut("DM0003");

        var updates = Run([FakeRule.RulingOut("DM0001"), heap, unselected], new AnalysisOptions { MaxCost = RuleCost.Stacks, RuleIds = new HashSet<string> { "DM0001", "DM0002" } }, TestContext.Current.CancellationToken);
        var report = Completed(updates);

        Assert.Equal([("DM0001", RuleOutcome.RuledOut, null), ("DM0002", RuleOutcome.Skipped, OutcomeReason.CostLimit)], report.Rules.Select(r => (r.RuleId, r.Outcome, r.ReasonCode)));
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
    public void Later_rule_can_cite_an_earlier_finding_instead_of_reporting_it_again()
    {
        var citing = new FakeRule("DM0002", RuleCost.Stacks, (context, _) =>
            new Detected([]) { ReportedBy = [context.PriorFindings[0].Id], Note = "F1 already reports it." });

        var report = Analyze([FakeRule.Finding("DM0001"), citing]);

        Assert.Single(report.Findings);
        RuleRun run = report.Rules[1];
        Assert.Equal((RuleOutcome.Found, "F1 already reports it."), (run.Outcome, run.Message));
        Assert.Equal(["F1"], run.FindingIds);
    }

    [Fact]
    public void Citing_the_same_earlier_finding_twice_fails_the_rule()
    {
        var citing = new FakeRule("DM0002", RuleCost.Stacks, (context, _) =>
            new Detected([]) { ReportedBy = [context.PriorFindings[0].Id, context.PriorFindings[0].Id], Note = "Twice." });

        var report = Analyze([FakeRule.Finding("DM0001"), citing]);

        Assert.Equal(RuleOutcome.Failed, report.Rules[1].Outcome);
        Assert.EndsWith("ReportedBy names F1 twice.", report.Rules[1].Message, StringComparison.Ordinal);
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
        { "null reported-by list", context => new Detected([NewFinding(context)]) { ReportedBy = null! } },
        { "reported by an unknown finding", _ => new Detected([]) { ReportedBy = ["F42"], Note = "F42 reports it." } },
        {
            "reported by its own finding",
            context =>
            {
                Finding finding = NewFinding(context);
                return new Detected([finding]) { ReportedBy = [finding.Id], Note = "It reports it." };
            }
        },
        { "reported by without a note", _ => new Detected([]) { ReportedBy = ["F42"] } },
        { "note without reported by", context => new Detected([NewFinding(context)]) { Note = "Nothing cited." } },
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
            "subject kind only reading produces",
            context => new Detected([context.CreateFinding(FindingRole.Info, Severity.Info, Confidence.Low, [new MessageArgument { Text = "x" }], [Subject.Thread(4) with { Kind = SubjectKind.Unknown }], [])])
        },
        {
            "evidence kind only reading produces",
            context =>
            {
                string evidence = context.AddEvidence(new UnknownEvidence { Kind = "later", Title = "later" });
                return new RuledOut("nothing") { EvidenceIds = [evidence] };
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
        Assert.StartsWith("The check returned an invalid result", run.Message, StringComparison.Ordinal);
        Assert.Empty(report.Findings);
        Assert.Empty(report.Evidence);
    }

    [Fact]
    public void Without_a_runtime_nothing_is_analysed()
    {
        var runner = new AnalysisRunner([FakeRule.RulingOut("DM0001")]);
        var failedDump = Dump with { Runtimes = [new RuntimeSummary(RuntimeKind.Core, null, null, "libcoreclr.so", null, [], null, null, null, null, null, "No DAC was found.", RuntimeOpenError.DacNotFound)] };

        var report = Completed(runner.Execute(failedDump, state: null, new AnalysisOptions(), TimeProvider.System.GetTimestamp(), 0, TestContext.Current.CancellationToken));

        Assert.Equal(AnalysisStatus.Failed, report.Status);
        Assert.Equal(VerdictKind.NotAnalyzed, report.Verdict.Kind);
        Assert.Equal(
            "The dump was not analysed: neither this machine nor the symbol servers have the DAC for the .NET build in the dump, the file DumpMiner reads "
            + "that runtime with. That happens with a .NET build that Microsoft did not publish, such as one built from source, and then a machine with the "
            + "same build can analyse the dump; it also happens with a damaged dump.",
            report.Verdict.Text);
        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal((RuleOutcome.Skipped, OutcomeReason.NoRuntime), (run.Outcome, run.ReasonCode));
    }

    [Fact]
    public void A_runtime_that_could_not_be_opened_makes_the_report_partial()
    {
        var dump = Dump with
        {
            Runtimes =
            [
                new RuntimeSummary(RuntimeKind.Core, "11.0.0", null, "libcoreclr.so", null, [], 3, 0, 1, true, false, null, null),
                new RuntimeSummary(RuntimeKind.Core, null, null, "other/libcoreclr.so", null, [], null, null, null, null, null, "No DAC was found.", RuntimeOpenError.DacNotFound),
            ],
        };
        var runner = new AnalysisRunner([FakeRule.RulingOut("DM0001")]);

        var report = Completed(runner.Execute(dump, new AnalysisState(dump, null!, default), new AnalysisOptions(), TimeProvider.System.GetTimestamp(), 0, TestContext.Current.CancellationToken));

        Assert.Equal((AnalysisStatus.Partial, RuleOutcome.RuledOut), (report.Status, Assert.Single(report.Rules).Outcome));
        Assert.Equal(
            "No known problem was found. Ruled out 1 of 1 checks. Only the problems the checks look for were checked, so this does not show that the process is healthy. "
            + "The rules checked only .NET 11.0.0. The process also loaded .NET (version unknown), which DumpMiner could not read, because neither this machine nor "
            + "the symbol servers have its DAC, the file DumpMiner reads it with.",
            report.Verdict.Text);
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
        Assert.Equal("Problem with {0}.", created.Message.Template);
        Assert.Equal(("DM0001", "fake-problem"), (created.RuleId, created.Problem));
    }

    [Fact]
    public void A_finding_can_use_another_template_its_rule_declares_and_says_which()
    {
        CompositeFormat declared = CompositeFormat.Parse("{0} waits for {1}.");
        Finding? created = null;
        var rule = new FakeRule(
            "DM0001",
            RuleCost.Stacks,
            (context, _) =>
            {
                MessageArgument[] two = [new() { Text = "Thread 4" }, new() { Text = "lock {x}" }];
                Assert.Throws<ArgumentException>(() => context.CreateFinding(FindingRole.Info, Severity.Info, Confidence.Low, two, [], [], messageFormat: CompositeFormat.Parse("{0} is {1}.")));
                Assert.Throws<ArgumentException>(() => context.CreateFinding(FindingRole.Info, Severity.Info, Confidence.Low, [two[0]], [], [], messageFormat: declared));
                created = context.CreateFinding(FindingRole.Info, Severity.Info, Confidence.Low, two, [], [], messageFormat: CompositeFormat.Parse(declared.Format));
                return new Detected([created]);
            },
            otherMessageFormats: [declared]);

        AnalysisReport report = Analyze([rule]);

        Assert.Equal(RuleOutcome.Found, Assert.Single(report.Rules).Outcome);
        Assert.Equal("Thread 4 waits for lock {x}.", created!.Message.Text);
        Assert.Equal("{0} waits for {1}.", created.Message.Template);
        Assert.Equal(["Problem with {0}.", "{0} waits for {1}."], RuleCatalog.Create([rule.Descriptor]).Rules[0].MessageTemplates);
    }

    [Theory]
    [InlineData(1.0, true, HeapAccess.Contents, RuleOutcome.RuledOut, null)]
    [InlineData(0.98, true, HeapAccess.Objects, RuleOutcome.RuledOut, null)]
    [InlineData(0.98, true, HeapAccess.Contents, RuleOutcome.Inconclusive, OutcomeReason.HeapContentsPartial)]
    [InlineData(0.13, false, HeapAccess.Objects, RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump)]
    [InlineData(0.13, false, HeapAccess.None, RuleOutcome.RuledOut, null)]
    [InlineData(null, null, HeapAccess.Objects, RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump)]
    public void Ruling_out_needs_the_heap_data_the_rule_reads(double? coverage, bool? walkable, HeapAccess access, RuleOutcome outcome, OutcomeReason? reason)
    {
        var report = AnalyzeWithHeap(coverage, walkable, FakeRule.RulingOut("DM0001", heapAccess: access));

        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal((outcome, reason), (run.Outcome, run.ReasonCode));
        Assert.Equal(reason is null ? AnalysisStatus.Complete : AnalysisStatus.Partial, report.Status);
    }

    [Fact]
    public void A_dump_without_the_heap_turns_ruled_out_into_an_inconclusive_verdict()
    {
        var report = AnalyzeWithHeap(0.13, false, FakeRule.RulingOut("DM0001", RuleCost.Heap, HeapAccess.Objects), FakeRule.RulingOut("DM0002"));

        RuleRun run = report.Rules[1];
        Assert.Equal(
            "Not here. This does not rule the problem out, because the dump does not hold the whole managed heap, so a heap walk can miss objects.",
            run.Message);
        Assert.Equal(VerdictKind.Inconclusive, report.Verdict.Kind);
        Assert.Empty(report.Verdict.FindingIds);
        Assert.Equal(
            "Inconclusive. No known problem was found, but 1 of 2 checks could not decide, so its problem may be present, because the dump does not hold the whole managed heap, "
            + "so a heap walk can miss objects. Ruled out 1 of 2 checks. To check them, take a full dump: dotnet-dump collect --type Full -p "
            + "<pid>, or on Windows procdump -ma <pid> or Task Manager's Create dump file.",
            report.Verdict.Text);
    }

    [Fact]
    public void A_dump_written_during_a_garbage_collection_is_inconclusive_and_asks_for_another_dump()
    {
        var report = AnalyzeWithHeap(1, false, FakeRule.RulingOut("DM0001", RuleCost.Heap));

        Assert.Equal(OutcomeReason.HeapNotInDump, Assert.Single(report.Rules).ReasonCode);
        Assert.Equal(
            "Inconclusive. This dump cannot answer the checks: 1 of 1 checks could not decide, so its problem may be present, because the dump was written during a garbage "
            + "collection, so a heap walk can miss objects. Ruled out 0 of 1 checks. To check them, capture the dump again.",
            report.Verdict.Text);
    }

    [Fact]
    public void Missing_object_contents_give_no_advice_to_capture_again()
    {
        var report = AnalyzeWithHeap(0.98, true, FakeRule.RulingOut("DM0001", RuleCost.Heap, HeapAccess.Contents));

        Assert.Equal(
            "Inconclusive. This dump cannot answer the checks: 1 of 1 checks could not decide, so its problem may be present, because the dump lacks the contents of some objects, "
            + "such as parts of large arrays that were never written. Ruled out 0 of 1 checks.",
            report.Verdict.Text);
    }

    [Fact]
    public void Findings_stand_whatever_the_dump_holds()
    {
        var report = AnalyzeWithHeap(0.13, false, FakeRule.Finding("DM0001", heapAccess: HeapAccess.Contents));

        Assert.Equal(RuleOutcome.Found, Assert.Single(report.Rules).Outcome);
        Assert.Equal((AnalysisStatus.Complete, VerdictKind.Diagnosed), (report.Status, report.Verdict.Kind));
    }

    [Fact]
    public void A_rule_can_stop_early_when_the_dump_lacks_what_it_reads()
    {
        Inconclusive? onWalkable = null;
        var rule = new FakeRule("DM0001", RuleCost.Heap, (context, _) =>
        {
            onWalkable = context.HeapShortfall(HeapAccess.Objects);
            return context.HeapShortfall(HeapAccess.Contents) ?? throw new InvalidOperationException("The heap is partial.");
        });

        var report = AnalyzeWithHeap(0.98, true, rule);

        Assert.Null(onWalkable);
        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.HeapContentsPartial), (run.Outcome, run.ReasonCode));
        Assert.Equal("The dump lacks the contents of some objects, such as parts of large arrays that were never written.", run.Message);
    }

    [Fact]
    public void A_rule_that_needs_objects_stops_early_on_a_heap_that_is_not_walkable()
    {
        var report = AnalyzeWithHeap(0.13, false, new FakeRule("DM0001", RuleCost.Heap, (context, _) => context.HeapShortfall(HeapAccess.Objects) ?? throw new InvalidOperationException("The heap is partial.")));

        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal((RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump), (run.Outcome, run.ReasonCode));
        Assert.Equal("The dump does not hold the whole managed heap, so a heap walk can miss objects.", run.Message);
    }

    [Fact]
    public void Findings_with_an_inconclusive_rule_keep_their_verdict_and_make_the_report_partial()
    {
        var report = AnalyzeWithHeap(0.13, false, FakeRule.Finding("DM0001"), FakeRule.RulingOut("DM0002", RuleCost.Heap));

        Assert.Equal((AnalysisStatus.Partial, VerdictKind.Diagnosed), (report.Status, report.Verdict.Kind));
        Assert.Equal(RuleOutcome.Inconclusive, report.Rules[1].Outcome);
        Assert.EndsWith(" 1 of 2 checks could not decide, so its problem may be present, because the dump does not hold the whole managed heap, so a heap walk can miss objects. "
            + "To check them, take a full dump: dotnet-dump collect --type Full -p <pid>, or on Windows procdump -ma <pid> or Task Manager's Create dump file.", report.Verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_problem_that_cannot_occur_stays_not_applicable_without_the_heap()
    {
        var report = AnalyzeWithHeap(0, false, new FakeRule("DM0001", RuleCost.Heap, (_, _) => new NotApplicable("No cache type.")));

        RuleRun run = Assert.Single(report.Rules);
        Assert.Equal((RuleOutcome.NotApplicable, null), (run.Outcome, run.ReasonCode));
    }

    [Fact]
    public void A_rule_that_walks_the_heap_must_declare_heap_access()
    {
        var exception = Assert.Throws<ArgumentException>(() => new AnalysisRunner([FakeRule.RulingOut("DM0001", RuleCost.Heap, HeapAccess.None)]));

        Assert.StartsWith("DM0001 walks the heap", exception.Message, StringComparison.Ordinal);
    }

    private static DumpSummary WithHeap(double? coverage, bool? walkable) =>
        new("/dumps/app.dmp", DumpOS.Linux, "X64", [new RuntimeSummary(RuntimeKind.Core, "11.0.0", null, "libcoreclr.so", null, [], 3, 1 << 20, coverage, walkable, false, null, null)]);

    private static AnalysisReport AnalyzeWithHeap(double? coverage, bool? walkable, params IRule[] rules)
    {
        var dump = WithHeap(coverage, walkable);
        var state = new AnalysisState(dump, runtime: null!, TestContext.Current.CancellationToken);
        return Completed(new AnalysisRunner(rules).Execute(dump, state, new AnalysisOptions(), TimeProvider.System.GetTimestamp(), 0, TestContext.Current.CancellationToken));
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
