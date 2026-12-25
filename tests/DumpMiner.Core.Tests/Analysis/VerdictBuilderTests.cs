// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Analysis;

public sealed class VerdictBuilderTests
{
    private static readonly DumpSummary OneRuntime = Opened(1, true);

    private static readonly RuntimeSummary Net8 =
        new(RuntimeKind.Core, "8.0.34", null, "/usr/share/dotnet/shared/Microsoft.NETCore.App/8.0.34/libcoreclr.so", null, [], 3, 1 << 20, 1, true, false, null, null);

    [Fact]
    public void Without_findings_the_verdict_says_what_was_ruled_out_and_what_was_not_checked()
    {
        var verdict = VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut), Run(RuleOutcome.RuledOut), Run(RuleOutcome.Skipped, OutcomeReason.CostLimit)], OneRuntime);

        Assert.Equal(VerdictKind.NoFindings, verdict.Kind);
        Assert.Equal(
            "No known problem was found. Ruled out 2 of 3 checks; 1 was left out by the cost limit. Only the problems the checks look for were checked, so this does not show that the process is healthy.",
            verdict.Text);
        Assert.Empty(verdict.FindingIds);
    }

    [Fact]
    public void Without_findings_the_verdict_states_what_a_check_saw_while_it_ruled_its_problem_out()
    {
        const string Fact = "Most of the live heap, 90.0 MiB of 95.0 MiB, is 12 System.Char[] objects.";
        var clean = VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut) with { Notable = Fact }], OneRuntime);
        var cancelled = VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut) with { Notable = Fact }, Run(RuleOutcome.Cancelled)], OneRuntime);

        Assert.Equal(VerdictKind.NoFindings, clean.Kind);
        Assert.Equal(
            $"No known problem was found. {Fact} Ruled out 1 of 1 checks. Only the problems the checks look for were checked, so this does not show that the process is healthy.",
            clean.Text);
        Assert.Equal(
            $"Inconclusive. No known problem was found, but 1 of 2 checks did not finish, because the analysis was cancelled. {Fact} Ruled out 1 of 2 checks.",
            cancelled.Text);
    }

    [Fact]
    public void The_tally_counts_checks_whose_problem_cannot_occur_apart_from_checks_left_out()
    {
        var verdict = VerdictBuilder.Build(
            [],
            [Run(RuleOutcome.RuledOut), Run(RuleOutcome.NotApplicable), Run(RuleOutcome.Skipped, OutcomeReason.CostLimit), Run(RuleOutcome.Skipped, OutcomeReason.CostLimit)],
            OneRuntime);

        Assert.StartsWith("No known problem was found. Ruled out 1 of 4 checks; 1 does not apply to this dump, and 2 were left out by the cost limit. ", verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_findings_a_rule_that_failed_makes_the_verdict_inconclusive_and_is_named()
    {
        var verdict = VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut), Run(RuleOutcome.Failed, id: "DM0002"), Run(RuleOutcome.Failed, id: "DM0003"), Run(RuleOutcome.Failed, id: "DM0004")], OneRuntime);

        Assert.Equal(VerdictKind.Inconclusive, verdict.Kind);
        Assert.Equal(
            "Inconclusive. Most checks could not decide: 3 of 4 checks failed (DM0002, DM0003 and DM0004). Ruled out 1 of 4 checks.",
            verdict.Text);
    }

    [Fact]
    public void Many_failed_rules_are_named_up_to_three()
    {
        var verdict = VerdictBuilder.Build([], [.. Enumerable.Range(1, 5).Select(i => Run(RuleOutcome.Failed, id: $"DM000{i}"))], OneRuntime);

        Assert.StartsWith("Inconclusive. No check could decide: 5 of 5 checks failed (DM0001, DM0002, DM0003 and 2 others).", verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_findings_a_cancelled_rule_makes_the_verdict_inconclusive()
    {
        var verdict = VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut), Run(RuleOutcome.Cancelled)], OneRuntime);

        Assert.Equal(VerdictKind.Inconclusive, verdict.Kind);
        Assert.Equal(
            "Inconclusive. No known problem was found, but 1 of 2 checks did not finish, because the analysis was cancelled. Ruled out 1 of 2 checks.",
            verdict.Text);
    }

    [Fact]
    public void A_rule_stopped_by_the_time_limit_or_a_crash_is_counted_once()
    {
        var verdict = VerdictBuilder.Build(
            [],
            [Run(RuleOutcome.Failed, OutcomeReason.EngineCrashed, title: "Async hang"), Run(RuleOutcome.Cancelled, OutcomeReason.EngineCrashed), Run(RuleOutcome.Failed, id: "DM0005")],
            OneRuntime);

        Assert.Equal(
            "Inconclusive. No check could decide: 2 of 3 checks did not finish, because the analysis engine stopped, usually because the runtime's DAC "
            + "crashed on a damaged dump, and 1 of 3 checks failed (DM0005). Ruled out 0 of 3 checks. "
            + "Leaving out the check that stopped the engine (Async hang) can check the others.",
            verdict.Text);
    }

    [Fact]
    public void Without_a_check_that_stopped_the_engine_the_remedy_is_to_analyse_again()
    {
        var verdict = VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut), Run(RuleOutcome.Cancelled, OutcomeReason.EngineCrashed)], OneRuntime);

        Assert.EndsWith(" Ruled out 1 of 2 checks. Analysing the dump again may check them.", verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_check_cut_off_by_the_time_limit_says_that_a_longer_limit_can_check_it()
    {
        var verdict = VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut), Run(RuleOutcome.Cancelled, OutcomeReason.TimeLimit)], OneRuntime);

        Assert.Equal(
            "Inconclusive. No known problem was found, but 1 of 2 checks did not finish, because the analysis ran past its time limit. Ruled out 1 of 2 checks. "
            + "A longer time limit can check them.",
            verdict.Text);
    }

    [Theory]
    [InlineData(30 * 60, "30 minutes")]
    [InlineData(2 * 60 * 60, "2 hours")]
    [InlineData(1, "1 second")]
    [InlineData(90, "90 seconds")]
    [InlineData(30 * 60 - 0.03, "30 minutes")]
    [InlineData(0.2, "1 second")]
    public void A_verdict_names_the_time_limit_the_checks_ran_past(double seconds, string limit)
    {
        var verdict = VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut), Run(RuleOutcome.Cancelled, OutcomeReason.TimeLimit)], OneRuntime, TimeSpan.FromSeconds(seconds));

        Assert.Contains($"because the analysis ran past its time limit of {limit}.", verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_time_limit_that_stopped_most_checks_is_said_first_instead_of_that_no_problem_was_found()
    {
        var most = VerdictBuilder.Build(
            [],
            [Run(RuleOutcome.RuledOut), Run(RuleOutcome.Cancelled, OutcomeReason.TimeLimit), Run(RuleOutcome.Cancelled, OutcomeReason.TimeLimit)],
            OneRuntime,
            TimeSpan.FromMinutes(30));
        var every = VerdictBuilder.Build([], [Run(RuleOutcome.Cancelled, OutcomeReason.TimeLimit), Run(RuleOutcome.Cancelled, OutcomeReason.TimeLimit)], OneRuntime);

        Assert.Equal(
            "Inconclusive. The time limit stopped most checks: 2 of 3 checks did not finish, because the analysis ran past its time limit of 30 minutes. "
            + "Ruled out 1 of 3 checks. A longer time limit can check them.",
            most.Text);
        Assert.StartsWith("Inconclusive. The time limit stopped every check: 2 of 2 checks did not finish", every.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Most_checks_not_deciding_for_different_reasons_is_said_first()
    {
        var verdict = VerdictBuilder.Build(
            [],
            [Run(RuleOutcome.RuledOut), Run(RuleOutcome.Cancelled, OutcomeReason.TimeLimit), Run(RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump)],
            OneRuntime);

        Assert.StartsWith("Inconclusive. Most checks could not decide: 1 of 3 checks could not decide", verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dump_that_keeps_most_checks_from_deciding_says_so_first_instead_of_that_no_problem_was_found()
    {
        var verdict = VerdictBuilder.Build(
            [],
            [Run(RuleOutcome.RuledOut), Run(RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump), Run(RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump)],
            OneRuntime);
        var few = VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut), Run(RuleOutcome.RuledOut), Run(RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump)], OneRuntime);

        Assert.StartsWith("Inconclusive. This dump cannot answer most checks: 2 of 3 checks could not decide, so their problems may be present", verdict.Text, StringComparison.Ordinal);
        Assert.StartsWith("Inconclusive. No known problem was found, but 1 of 3 checks could not decide", few.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Checks_that_do_not_read_the_runtime_make_the_verdict_inconclusive_and_say_that_they_could_not_be_done()
    {
        var verdict = VerdictBuilder.Build(
            [],
            [Run(RuleOutcome.RuledOut), Run(RuleOutcome.Inconclusive, OutcomeReason.RuntimeNotSupported), Run(RuleOutcome.Inconclusive, OutcomeReason.RuntimeNotSupported)],
            OneRuntime);

        Assert.Equal(VerdictKind.Inconclusive, verdict.Kind);
        Assert.Equal(
            "Inconclusive. Most checks could not decide: 2 of 3 checks could not be done, because they do not read this .NET runtime's data. Ruled out 1 of 3 checks.",
            verdict.Text);
    }

    [Fact]
    public void A_check_that_does_not_read_the_platform_makes_the_verdict_inconclusive_and_says_what_it_needs()
    {
        var verdict = VerdictBuilder.Build(
            [],
            [Run(RuleOutcome.RuledOut), Run(RuleOutcome.RuledOut), Run(RuleOutcome.Inconclusive, OutcomeReason.PlatformNotSupported)],
            OneRuntime);

        Assert.Equal(VerdictKind.Inconclusive, verdict.Kind);
        Assert.Equal(
            "Inconclusive. No known problem was found, but 1 of 3 checks could not be done, because it needs what DumpMiner reads in x64 dumps of Windows and Linux only. Ruled out 2 of 3 checks.",
            verdict.Text);
    }

    [Fact]
    public void A_check_that_does_not_read_the_runtime_is_counted_apart_from_checks_the_dump_could_not_decide()
    {
        var verdict = VerdictBuilder.Build(
            [Finding("F1", FindingRole.Cause, Confidence.High, Severity.High)],
            [Run(RuleOutcome.Found), Run(RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump), Run(RuleOutcome.Inconclusive, OutcomeReason.RuntimeNotSupported)],
            Opened(0.13, false));

        Assert.Equal(VerdictKind.Diagnosed, verdict.Kind);
        Assert.Equal(
            "Sentence F1. 1 of 3 checks could not decide, so its problem may be present, because the dump does not hold the whole managed heap, so a heap walk can "
            + "miss objects, and 1 of 3 checks could not be done, because it does not read this .NET runtime's data. To check them, take a full dump: "
            + "dotnet-dump collect --type Full -p <pid>, or on Windows procdump -ma <pid> or Task Manager's Create dump file.",
            verdict.Text);
    }

    [Fact]
    public void A_dump_written_during_a_garbage_collection_is_worth_capturing_again()
    {
        var verdict = VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut), Run(RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump)], Opened(1, false));

        Assert.Equal(
            "Inconclusive. No known problem was found, but 1 of 2 checks could not decide, so its problem may be present, because the dump was written during a "
            + "garbage collection, so a heap walk can miss objects. Ruled out 1 of 2 checks. To check them, capture the dump again.",
            verdict.Text);
    }

    [Fact]
    public void A_crash_during_a_garbage_collection_is_not_sent_to_be_captured_again()
    {
        Finding crash = Finding("F1", FindingRole.Cause, Confidence.High, Severity.Critical) with { RuleId = "DM0013", Problem = "fatal-error" };

        var verdict = VerdictBuilder.Build([crash], [Run(RuleOutcome.Found), Run(RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump)], Opened(1, false));

        Assert.Equal(
            "Sentence F1. 1 of 2 checks could not decide, so its problem may be present, because the dump was written during a garbage collection, so a heap "
            + "walk can miss objects.",
            verdict.Text);
    }

    [Theory]
    [InlineData(RuleOutcome.NotApplicable, null)]
    [InlineData(RuleOutcome.Skipped, OutcomeReason.CostLimit)]
    public void Without_findings_a_rule_the_caller_left_out_or_that_cannot_apply_still_allows_no_findings(RuleOutcome outcome, OutcomeReason? reason)
    {
        var verdict = VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut), Run(outcome, reason)], OneRuntime);

        Assert.Equal(VerdictKind.NoFindings, verdict.Kind);
    }

    [Fact]
    public void A_diagnosis_also_names_the_rules_that_failed()
    {
        var verdict = VerdictBuilder.Build([Finding("F1", FindingRole.Cause, Confidence.High, Severity.High)], [Run(RuleOutcome.Found), Run(RuleOutcome.Failed, id: "DM0002")], OneRuntime);

        Assert.Equal(VerdictKind.Diagnosed, verdict.Kind);
        Assert.Equal("Sentence F1. 1 of 2 checks failed (DM0002).", verdict.Text);
    }

    [Fact]
    public void A_proven_cause_is_a_diagnosis()
    {
        var verdict = VerdictBuilder.Build([Finding("F1", FindingRole.Symptom, Confidence.High, Severity.Critical), Finding("F2", FindingRole.Cause, Confidence.High, Severity.High)], [], OneRuntime);

        Assert.Equal(VerdictKind.Diagnosed, verdict.Kind);
        Assert.Equal("Sentence F2. There is 1 other finding.", verdict.Text);
        Assert.Equal(["F2"], verdict.FindingIds);
    }

    [Fact]
    public void Another_rule_s_finding_about_the_same_subjects_is_not_counted_as_another_finding()
    {
        Subject thread = new() { Kind = SubjectKind.Thread, Id = "4" };
        Subject exception = new() { Kind = SubjectKind.HeapObject, Id = "0x7f10" };
        Subject other = new() { Kind = SubjectKind.Thread, Id = "5" };
        Finding lead = Finding("F1", FindingRole.Cause, Confidence.High, Severity.Critical) with { Subjects = [thread, exception] };
        Finding twin = Finding("F2", FindingRole.Symptom, Confidence.High, Severity.High) with { Subjects = [exception, thread] };
        Finding apart = Finding("F3", FindingRole.Symptom, Confidence.High, Severity.High) with { Subjects = [thread, exception, other] };

        Assert.Equal("Sentence F1.", VerdictBuilder.Build([lead, twin], [], OneRuntime).Text);
        Assert.Equal("Sentence F1. There is 1 other finding.", VerdictBuilder.Build([lead, twin, apart], [], OneRuntime).Text);
    }

    [Fact]
    public void A_fact_about_what_another_finding_found_is_not_counted_as_another_finding()
    {
        Finding lead = Finding("F1", FindingRole.Symptom, Confidence.High, Severity.Critical) with { EvidenceIds = ["E1"] };
        Finding second = Finding("F2", FindingRole.Symptom, Confidence.High, Severity.High) with { EvidenceIds = ["E2"] };
        Finding fact = Finding("F3", FindingRole.Info, Confidence.High, Severity.Info) with { EvidenceIds = ["E3", "E1"] };
        Finding factOfSecond = Finding("F4", FindingRole.Info, Confidence.High, Severity.Info) with { EvidenceIds = ["E4", "E2"] };
        Finding apart = Finding("F5", FindingRole.Info, Confidence.High, Severity.Info) with { EvidenceIds = ["E5"] };
        const string Lead = "Best lead, not proven: Sentence F1. It shows what went wrong, but no check found the cause.";

        Assert.Equal(Lead, VerdictBuilder.Build([lead, fact], [], OneRuntime).Text);
        Assert.Equal($"{Lead} There is 1 other finding.", VerdictBuilder.Build([lead, second, fact, factOfSecond], [], OneRuntime).Text);
        Assert.Equal($"{Lead} There is 1 other finding.", VerdictBuilder.Build([lead, fact, apart], [], OneRuntime).Text);
    }

    [Fact]
    public void An_unproven_cause_is_inconclusive_and_named_as_the_likely_cause()
    {
        var verdict = VerdictBuilder.Build([Finding("F1", FindingRole.Cause, Confidence.Low, Severity.Critical), Finding("F2", FindingRole.Cause, Confidence.Medium, Severity.Medium)], [], OneRuntime);

        Assert.Equal(VerdictKind.Inconclusive, verdict.Kind);
        Assert.Equal("Likely cause, not proven: Sentence F2. The evidence fits it, but does not rule out every other explanation. There is 1 other finding.", verdict.Text);
    }

    [Fact]
    public void An_unproven_cause_says_what_its_rule_doubts()
    {
        Finding lead = Finding("F1", FindingRole.Cause, Confidence.Medium, Severity.High) with { Doubt = "One dump cannot show whether it is on purpose." };

        Assert.Equal("Likely cause, not proven: Sentence F1. One dump cannot show whether it is on purpose.", VerdictBuilder.Build([lead], [], OneRuntime).Text);
    }

    [Theory]
    [InlineData(FindingRole.Cause, Confidence.Low, "It rests on a pattern that other explanations fit as well.")]
    [InlineData(FindingRole.Mechanism, Confidence.High, "It shows how the process failed, but no check found the cause.")]
    [InlineData(FindingRole.Symptom, Confidence.High, "It shows what went wrong, but no check found the cause.")]
    [InlineData(FindingRole.Contributing, Confidence.High, "It makes a failure worse or more likely, but no check found the cause.")]
    [InlineData(FindingRole.Separate, Confidence.High, "It is a problem of its own, and no check found the cause of a failure.")]
    public void A_best_lead_says_why_it_is_not_proven(FindingRole role, Confidence confidence, string why)
    {
        var verdict = VerdictBuilder.Build([Finding("F1", role, confidence, Severity.High)], [], OneRuntime);

        Assert.Equal(VerdictKind.Inconclusive, verdict.Kind);
        Assert.Equal($"{(role == FindingRole.Cause ? "Likely cause" : "Best lead")}, not proven: Sentence F1. {why}", verdict.Text);
    }

    [Fact]
    public void A_fact_worth_knowing_is_not_named_as_a_lead()
    {
        var verdict = VerdictBuilder.Build([Finding("F1", FindingRole.Info, Confidence.High, Severity.Info), Finding("F2", FindingRole.Info, Confidence.Low, Severity.Info)], [], OneRuntime);

        Assert.Equal(VerdictKind.Inconclusive, verdict.Kind);
        Assert.Equal("A fact worth knowing, to check: Sentence F1. There is 1 other finding.", verdict.Text);
        Assert.Equal(["F1"], verdict.FindingIds);
    }

    [Fact]
    public void A_fact_worth_knowing_also_says_which_checks_did_not_decide()
    {
        var verdict = VerdictBuilder.Build([Finding("F1", FindingRole.Info, Confidence.High, Severity.Info)], [Run(RuleOutcome.Found), Run(RuleOutcome.Failed, id: "DM0002")], OneRuntime);

        Assert.Equal("A fact worth knowing, to check: Sentence F1. 1 of 2 checks failed (DM0002).", verdict.Text);
    }

    [Fact]
    public void A_fact_worth_knowing_does_not_lead_over_a_weaker_finding_of_a_problem()
    {
        var verdict = VerdictBuilder.Build([Finding("F1", FindingRole.Info, Confidence.High, Severity.High), Finding("F2", FindingRole.Separate, Confidence.Low, Severity.Low)], [], OneRuntime);

        Assert.Equal(VerdictKind.Inconclusive, verdict.Kind);
        Assert.StartsWith("Best lead, not proven: Sentence F2. ", verdict.Text, StringComparison.Ordinal);
        Assert.Equal(["F2"], verdict.FindingIds);
    }

    [Theory]
    [InlineData(RuntimeOpenError.DacUnavailableOffline, "this machine does not have the DAC for the .NET build in the dump, the file DumpMiner reads that runtime with, and downloads are off. This is not a problem with the dump. Allowing the download, or opening the dump on a machine with the same .NET build, such as the one that made it, can let DumpMiner analyse it.")]
    [InlineData(RuntimeOpenError.DacNotFound, "neither this machine nor the symbol servers have the DAC for the .NET build in the dump, the file DumpMiner reads that runtime with. That happens with a .NET build that Microsoft did not publish, such as one built from source, and then a machine with the same build can analyse the dump; it also happens with a damaged dump.")]
    [InlineData(RuntimeOpenError.RuntimeNotIdentified, "it does not record which .NET build it holds, so DumpMiner could not match the DAC for the .NET build in the dump, the file DumpMiner reads that runtime with, on this machine, and could not ask the symbol servers for it. That happens with a damaged dump. The command-line tool can still analyse it when given the DAC of the same .NET build with --dac.")]
    [InlineData(RuntimeOpenError.DacFetchFailed, "the DAC for the .NET build in the dump, the file DumpMiner reads that runtime with, could not be downloaded, or its downloaded copy could not be used. This is not a problem with the dump. Opening it again once this machine can reach the symbol server, the site DumpMiner downloads the DAC from (it sends only the runtime's build ID), or on a machine with the same .NET build, can let DumpMiner analyse it.")]
    [InlineData(RuntimeOpenError.DacSignatureRejected, "the DAC for the .NET build in the dump, the file DumpMiner reads that runtime with, failed the signature check, so DumpMiner did not load it. This is not a problem with the dump.")]
    [InlineData(RuntimeOpenError.CrossPlatform, "it comes from another operating system, and the DAC for the .NET build in the dump, the file DumpMiner reads that runtime with, exists only for that one. Analyse it there.")]
    public void A_dump_not_analysed_for_want_of_a_DAC_says_what_would_let_it_run(RuntimeOpenError code, string reason)
    {
        var verdict = VerdictBuilder.NotAnalyzed(Dump(new RuntimeError("The DAC is missing.", code)));

        Assert.Equal(VerdictKind.NotAnalyzed, verdict.Kind);
        Assert.Equal($"The dump was not analysed: {reason}", verdict.Text);
    }

    [Fact]
    public void A_dump_file_cut_short_is_reported_as_such_and_not_as_a_missing_DAC()
    {
        var verdict = VerdictBuilder.NotAnalyzed(Dump(new RuntimeError("This dump file is incomplete: it has 1 of the 2 bytes its headers describe.", RuntimeOpenError.DumpTruncated)));

        Assert.Equal(VerdictKind.NotAnalyzed, verdict.Kind);
        Assert.Equal("The dump was not analysed: the dump file is incomplete, shorter than its own headers describe, as when a copy or download stops early. Copy it again, or take a new dump.", verdict.Text);
        Assert.DoesNotContain("DAC", verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_runtime_that_could_not_be_opened_with_its_DAC_is_reported_with_the_error()
    {
        var verdict = VerdictBuilder.NotAnalyzed(Dump(new RuntimeError("The DAC failed to load.", RuntimeOpenError.DacLoadFailed)));

        Assert.Equal("The dump could not be analysed: no .NET runtime in it could be opened (The DAC failed to load).", verdict.Text);
    }

    [Fact]
    public void A_dump_without_a_runtime_says_so_and_what_has_none()
    {
        var verdict = VerdictBuilder.NotAnalyzed(Dump(null));

        Assert.Equal("The dump could not be analysed: it holds no CoreCLR or .NET Framework runtime, the runtimes DumpMiner reads. A native program has none, and neither has a .NET program published with NativeAOT.", verdict.Text);
    }

    [Theory]
    [InlineData(DumpOS.Windows, "X86", RuntimeKind.Core, "its process ran as x86", "No DumpMiner is published for Windows on x86, but Microsoft publishes dotnet-dump for x86, which can analyse it where x86 programs run.")]
    [InlineData(DumpOS.Windows, "X86", RuntimeKind.Framework, "its process ran as x86", "No DumpMiner is published for Windows on x86, but a debugger that runs as x86, such as WinDbg, can analyse it with the SOS extension.")]
    [InlineData(DumpOS.Linux, "Arm64", RuntimeKind.Core, "its process ran as Arm64", "No DumpMiner is published for Linux on Arm64, but Microsoft publishes dotnet-dump for Arm64, which can analyse it where Arm64 programs run.")]
    [InlineData(DumpOS.Linux, "X64", RuntimeKind.Core, "its process ran as x64", "The DumpMiner for Linux on x64 can analyse it.")]
    public void A_dump_of_another_architecture_names_what_can_read_it_and_no_build_that_is_not_published(DumpOS os, string architecture, RuntimeKind kind, string start, string instead)
    {
        DumpSummary any = Dump(new RuntimeError("No DAC.", RuntimeOpenError.CrossArchitecture));
        DumpSummary dump = any with { OS = os, Architecture = architecture, Runtimes = [any.Runtimes[0] with { Kind = kind }] };

        var verdict = VerdictBuilder.NotAnalyzed(dump);

        Assert.StartsWith($"The dump was not analysed: {start}, and DumpMiner reads the .NET runtime in it only with a DAC", verdict.Text, StringComparison.Ordinal);
        Assert.Contains("This is not a problem with the dump.", verdict.Text, StringComparison.Ordinal);
        Assert.EndsWith(instead, verdict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_diagnosis_also_says_which_checks_the_dump_could_not_decide()
    {
        var verdict = VerdictBuilder.Build(
            [Finding("F1", FindingRole.Cause, Confidence.High, Severity.High)],
            [Run(RuleOutcome.Found), Run(RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump), Run(RuleOutcome.Inconclusive, OutcomeReason.HeapNotInDump)],
            Opened(0.13, false));

        Assert.Equal(VerdictKind.Diagnosed, verdict.Kind);
        Assert.Equal(
            "Sentence F1. 2 of 3 checks could not decide, so their problems may be present, because the dump does not hold the whole managed heap, so a heap walk can "
            + "miss objects. To check them, take a full dump: dotnet-dump collect --type Full -p <pid>, or on Windows procdump -ma <pid> or Task Manager's Create dump file.",
            verdict.Text);
    }

    [Fact]
    public void A_best_lead_also_says_which_checks_the_dump_could_not_decide()
    {
        var verdict = VerdictBuilder.Build(
            [Finding("F1", FindingRole.Cause, Confidence.Medium, Severity.High), Finding("F2", FindingRole.Symptom, Confidence.High, Severity.High)],
            [Run(RuleOutcome.Found), Run(RuleOutcome.Inconclusive, OutcomeReason.HeapContentsPartial)],
            Opened(0.98, true));

        Assert.Equal(
            "Likely cause, not proven: Sentence F1. The evidence fits it, but does not rule out every other explanation. There is 1 other finding. "
            + "1 of 2 checks could not decide, so its problem may be present, because the dump lacks the contents of some objects, such as parts of large arrays "
            + "that were never written.",
            verdict.Text);
    }

    private static Finding Finding(string id, FindingRole role, Confidence confidence, Severity severity) => new()
    {
        Id = id,
        RuleId = "DM0001",
        Problem = "p",
        Role = role,
        Severity = severity,
        Confidence = confidence,
        Message = new FindingMessage { Text = $"Sentence {id}.", Template = $"Sentence {id}.", Arguments = [] },
        Subjects = [],
        EvidenceIds = [],
        NotChecked = [],
    };

    [Fact]
    public void A_runtime_that_could_not_be_opened_is_named_with_why_and_the_checks_cover_only_the_one_that_was()
    {
        DumpSummary dump = OneRuntime with
        {
            Runtimes =
            [
                Net8,
                new RuntimeSummary(RuntimeKind.Framework, null, "4.8.10008.0", @"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\clr.dll", null, [], null, null, null, null, null, "No heap.", RuntimeOpenError.NoManagedHeap),
            ],
        };
        Finding lead = Finding("F1", FindingRole.Cause, Confidence.Medium, Severity.Medium);
        const string Scope =
            " The rules checked only .NET 8.0.34. The process also loaded .NET Framework (file version 4.8.10008.0), which has no managed heap that DumpMiner could read: "
            + "either it was loaded but not started, or not finished starting, when the dump was written, or the dump lacks or damages its memory.";

        var verdict = VerdictBuilder.Build([lead], [Run(RuleOutcome.Found)], dump);

        Assert.Equal(VerdictKind.Inconclusive, verdict.Kind);
        Assert.Equal($"Likely cause, not proven: Sentence F1. The evidence fits it, but does not rule out every other explanation.{Scope}", verdict.Text);
        Assert.Equal(VerdictKind.NoFindings, VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut)], dump).Kind);
        Assert.EndsWith(
            $"Only the problems the checks look for were checked, so this does not show that the process is healthy.{Scope}",
            VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut)], dump).Text,
            StringComparison.Ordinal);
        Assert.Equal($"Sentence F1.{Scope}", VerdictBuilder.Build([lead with { Confidence = Confidence.High }], [Run(RuleOutcome.Found)], dump).Text);
    }

    [Theory]
    [InlineData(null, null, "which they do not check")]
    [InlineData(RuntimeOpenError.DacNotFound, "No DAC.", "which DumpMiner could not read, because neither this machine nor the symbol servers have its DAC, the file DumpMiner reads it with")]
    [InlineData(RuntimeOpenError.DacUnavailableOffline, "No DAC.", "which DumpMiner could not read, because this machine does not have its DAC, the file DumpMiner reads it with, and downloads are off")]
    [InlineData(RuntimeOpenError.DacLoadFailed, "CreateDacInstance failed.", "which DumpMiner could not read: its DAC, the file DumpMiner reads it with, could not open it (CreateDacInstance failed)")]
    [InlineData(RuntimeOpenError.RuntimeNotIdentified, "No build identity.", "which DumpMiner could not read, because the dump does not record its .NET build, so its DAC could not be found")]
    [InlineData(RuntimeOpenError.DumpTruncated, "Cut short.", "which DumpMiner did not read, because the dump file is shorter than its own headers describe")]
    public void Each_other_runtime_is_named_with_what_became_of_it(RuntimeOpenError? code, string? error, string what)
    {
        RuntimeSummary other = code is null
            ? Net8 with { Version = "9.0.1", RuntimeModulePath = "/opt/dotnet/9.0.1/libcoreclr.so" }
            : new RuntimeSummary(RuntimeKind.Core, "9.0.1", null, "/opt/dotnet/9.0.1/libcoreclr.so", null, [], null, null, null, null, null, error, code);

        // The rules analyse the first runtime that opened, which a runtime that did not open can precede.
        DumpSummary dump = OneRuntime with { Runtimes = code is null ? [Net8, other] : [other, Net8] };

        Assert.Equal(
            $"Sentence F1. The rules checked only .NET 8.0.34. The process also loaded .NET 9.0.1, {what}.",
            VerdictBuilder.Build([Finding("F1", FindingRole.Cause, Confidence.High, Severity.High)], [], dump).Text);
    }

    [Fact]
    public void A_dump_whose_only_runtime_has_no_managed_heap_says_when_capturing_it_again_helps()
    {
        var verdict = VerdictBuilder.NotAnalyzed(Dump(new RuntimeError("No heap.", RuntimeOpenError.NoManagedHeap)));

        Assert.Equal(
            "The dump was not analysed: the .NET runtime in it has no managed heap that DumpMiner could read. Either the runtime had not started, or not finished starting, "
            + "when the dump was written, or the dump lacks or damages its memory; if the process was already running .NET code, capture the dump again.",
            verdict.Text);
    }

    private static DumpSummary Opened(double coverage, bool walkable) =>
        new("/dumps/shop.dmp", DumpOS.Linux, "X64", [new RuntimeSummary(RuntimeKind.Core, "11.0.0", null, "/usr/share/dotnet/libcoreclr.so", null, [], 3, 1 << 20, coverage, walkable, false, null, null)]);

    private sealed record RuntimeError(string Message, RuntimeOpenError Code);

    private static DumpSummary Dump(RuntimeError? error) => new(
        "/dumps/shop.dmp",
        DumpOS.Linux,
        "X64",
        error is null ? [] : [new RuntimeSummary(RuntimeKind.Core, "11.0.0", null, "/usr/share/dotnet/libcoreclr.so", null, [], null, null, null, null, null, error.Message, error.Code)]);

    private static RuleRun Run(RuleOutcome outcome, OutcomeReason? reason = null, string id = "DM0001", string title = "t") => new()
    {
        RuleId = id,
        Title = title,
        Problem = "p",
        Cost = RuleCost.Stacks,
        HelpUri = new Uri("https://example.com"),
        Outcome = outcome,
        ReasonCode = reason,
        FindingIds = [],
        EvidenceIds = [],
        Subjects = [],
    };
}
