// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

/// <summary>A rule whose behaviour is a lambda, for testing the runner without a dump.</summary>
internal sealed class FakeRule(
    string id,
    RuleCost cost,
    Func<RuleContext, CancellationToken, RuleResult> evaluate,
    HeapAccess? heapAccess = null,
    IReadOnlyList<CompositeFormat>? otherMessageFormats = null) : IRule
{
    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = id,
        Title = $"Fake {id}",
        Problem = "fake-problem",
        Cost = cost,
        HeapAccess = heapAccess ?? (cost == RuleCost.Heap ? HeapAccess.Objects : HeapAccess.None),
        Description = "A rule for tests.",
        MessageFormat = CompositeFormat.Parse("Problem with {0}."),
        OtherMessageFormats = otherMessageFormats ?? [],
    };

    public int Calls { get; private set; }

    public static FakeRule RulingOut(string id, RuleCost cost = RuleCost.Stacks, HeapAccess? heapAccess = null) =>
        new(id, cost, (_, _) => new RuledOut("Not here."), heapAccess);

    public static FakeRule Finding(string id, RuleCost cost = RuleCost.Stacks, FindingRole role = FindingRole.Cause, Confidence confidence = Confidence.High, HeapAccess? heapAccess = null) =>
        new(id, cost, (context, _) =>
        {
            string evidence = context.AddEvidence(new CounterEvidence { Title = "a counter", Name = "items", Value = 1, Unit = CounterUnit.Count });
            return new Detected([context.CreateFinding(role, Severity.High, confidence, [new MessageArgument { Text = id, EvidenceId = evidence }], [Subject.Type("T")], [evidence])]);
        }, heapAccess);

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        Calls++;
        return evaluate(context, cancellationToken);
    }
}
