// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;

namespace DumpMiner.Tests.Corpus;

/// <summary>What DM0102 and the verdict say when most of the live heap is in one place, but no root holds it alone.</summary>
public sealed class LargestHoldingTests
{
    public static TheoryData<string> SharedCases => Cases("live-calls");

    public static TheoryData<string> StackCases => Cases("in-flight-work-set");

    public static TheoryData<string> SpreadCases => Cases("idle");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static TheoryData<string> Cases(string scenario) => CorpusCase.IdsOf(scenario).ToList() is [_, ..] ids ? [.. ids] : [CorpusCase.NoCorpus];

    [Theory]
    [MemberData(nameof(SharedCases))]
    public void Memory_that_several_roots_share_is_named_by_the_field_that_holds_it(string id)
    {
        AnalysisReport report = Analyze(id, out JsonObject facts, out LargestHolding? holding);
        string field = facts["heldBy"]!.GetValue<string>();
        string container = facts["heldIn"]!.GetValue<string>();

        Assert.Equal(("System.Char[]", field, container), (holding?.Type, holding?.Field, holding?.Container));
        AssertNearlyAll(2L * facts["calls"]!.GetValue<int>() * facts["characters"]!.GetValue<int>(), holding!.Bytes);
        AssertStated(report, holding, $" System.Char[] objects, which {container} holds through {field}.");
        Assert.Equal([Subject.Field(container), Subject.Field(field), Subject.Type("System.Char[]")], Assert.Single(report.Rules).Subjects);
    }

    [Theory]
    [MemberData(nameof(StackCases))]
    public void Memory_that_only_a_threads_stack_holds_is_named_too(string id)
    {
        AnalysisReport report = Analyze(id, out JsonObject facts, out LargestHolding? holding);

        // The pages' raw bytes are nearly all of them.
        string field = $"{facts["pageType"]!.GetValue<string>()}.";
        Assert.Equal((RootKind.Stack, "System.Byte[]"), (holding?.Root, holding?.Type));
        AssertNearlyAll(facts["pages"]!.GetValue<int>(), holding!.Objects);
        Assert.StartsWith(field, holding.Field, StringComparison.Ordinal);
        AssertStated(report, holding, $" System.Byte[] objects, held through {holding.Field}.");
    }

    [Theory]
    [MemberData(nameof(SpreadCases))]
    public void A_small_heap_has_no_such_place(string id)
    {
        AnalysisReport report = Analyze(id, out _, out LargestHolding? holding);

        Assert.Null(holding);
        Assert.DoesNotContain("Most of the live heap", report.Verdict.Text, StringComparison.Ordinal);
    }

    // A value left on a stack can hold one more of the objects by itself, which then does not count as held through the field.
    private static void AssertNearlyAll(long all, long found) => Assert.InRange(found, all * 9 / 10, all * 11 / 10);

    private static void AssertStated(AnalysisReport report, LargestHolding holding, string end)
    {
        RuleRun run = Assert.Single(report.Rules);
        Assert.Empty(report.Findings);
        Assert.Equal((VerdictKind.NoFindings, RuleOutcome.RuledOut), (report.Verdict.Kind, run.Outcome));
        string sentence = run.Message![run.Message!.IndexOf("Most of the live heap, ", StringComparison.Ordinal)..];
        Assert.EndsWith(end, sentence, StringComparison.Ordinal);
        Assert.StartsWith($"No known problem was found. {sentence} Ruled out 1 of 1 checks.", report.Verdict.Text, StringComparison.Ordinal);
        Assert.Contains($"Most of the live heap, {HeapFindings.ExactBytes(holding.Bytes)} of ", run.ExactMessage, StringComparison.Ordinal);
    }

    private static AnalysisReport Analyze(string id, out JsonObject facts, out LargestHolding? holding)
    {
        var corpusCase = CorpusCase.Load(id);
        facts = corpusCase.Facts;
        using (var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation))
        {
            var heap = new HeapGraph(session.Runtime!, Cancellation);
            using HeapDominators dominators = HeapDominators.Compute(heap, Cancellation);
            holding = LargestHolding.Find(heap, dominators, HeapFindings.MinSignificantBytes, Cancellation);
        }

        return AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0102" } }, Cancellation);
    }
}
