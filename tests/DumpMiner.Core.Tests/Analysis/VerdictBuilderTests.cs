// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class VerdictBuilderTests
{
    private static readonly HeapState Heap = new(1, true);

    [Fact]
    public void Without_findings_the_verdict_says_what_was_ruled_out_and_what_was_not_checked()
    {
        var verdict = VerdictBuilder.Build([], [Run(RuleOutcome.RuledOut), Run(RuleOutcome.RuledOut), Run(RuleOutcome.Skipped)], Heap);

        Assert.Equal(VerdictKind.NoFindings, verdict.Kind);
        Assert.Equal("No known problem was found. Ruled out 2 of 3 problems; 1 not checked.", verdict.Text);
        Assert.Empty(verdict.FindingIds);
    }

    [Fact]
    public void A_proven_cause_is_a_diagnosis()
    {
        var verdict = VerdictBuilder.Build([Finding("F1", FindingRole.Symptom, Confidence.High, Severity.Critical), Finding("F2", FindingRole.Cause, Confidence.High, Severity.High)], [], Heap);

        Assert.Equal(VerdictKind.Diagnosed, verdict.Kind);
        Assert.Equal("Sentence F2. There is 1 other finding.", verdict.Text);
        Assert.Equal(["F2"], verdict.FindingIds);
    }

    [Fact]
    public void An_unproven_cause_is_inconclusive_and_named_as_the_best_lead()
    {
        var verdict = VerdictBuilder.Build([Finding("F1", FindingRole.Cause, Confidence.Low, Severity.Critical), Finding("F2", FindingRole.Cause, Confidence.Medium, Severity.Medium)], [], Heap);

        Assert.Equal(VerdictKind.Inconclusive, verdict.Kind);
        Assert.Equal("Inconclusive. Best lead: Sentence F2. There is 1 other finding.", verdict.Text);
    }

    private static Finding Finding(string id, FindingRole role, Confidence confidence, Severity severity) => new()
    {
        Id = id,
        RuleId = "DM0001",
        Problem = "p",
        Role = role,
        Severity = severity,
        Confidence = confidence,
        Message = new FindingMessage { Text = $"Sentence {id}.", Arguments = [] },
        Subjects = [],
        EvidenceIds = [],
    };

    private static RuleRun Run(RuleOutcome outcome) => new()
    {
        RuleId = "DM0001",
        Title = "t",
        Problem = "p",
        Cost = RuleCost.Stacks,
        HelpUri = new Uri("https://example.com"),
        Outcome = outcome,
        FindingIds = [],
        EvidenceIds = [],
        Subjects = [],
    };
}
