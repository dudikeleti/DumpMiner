// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Evaluation;
using static DumpMiner.Tests.Evaluation.Build;

namespace DumpMiner.Tests.Evaluation;

public sealed class UsageScorerTests
{
    private const string NullReference = "System.NullReferenceException";

    private static readonly UsageLabel Customer = new(
        [new UseLabel("Shop.Invoice.Print", NullReference), new UseLabel("Shop.Cache.Load", NullReference), new UseLabel("Shop.Invoice.Check", null), new UseLabel("Shop.Invoice.Refuse", "System.ArgumentException")],
        [new ChangeLabel("Shop.Order.Close", true), new ChangeLabel("Shop.Order..ctor", false)],
        [new ChangeLabel("Shop.Import.Read", true), new ChangeLabel("Shop.Import.Open", false)]);

    [Fact]
    public void Only_methods_that_fail_as_the_one_that_crashed_have_to_be_found()
    {
        UsageResult result = UsageScorer.Score(Crash(1), Customer, Said(["Shop.Invoice.Print", "Shop.Cache<TKey, TValue>.Load", "Shop.Totals.Discount"], ["Shop.Order.Close", "Shop.Order..ctor"], ["Shop.Import.Read"]));

        Assert.False(result.Silent);
        Assert.Equal(["Shop.Invoice.Print", "Shop.Cache.Load"], result.Unchecked);
        Assert.Equal(result.Unchecked, result.Reported);
        Assert.Equal(["Shop.Order.Close", "Shop.Order..ctor"], result.Setters);
        Assert.Equal(["Shop.Order.Close", "Shop.Import.Read"], result.Writers);
        Assert.Equal((0, 0, 0), (result.Wrong.Count, result.SettersMissed.Count, result.WritersMissed.Count));
        Assert.Equal(["Shop.Import.Open"], result.Makers);
        Assert.Empty(result.MakersWrong);
    }

    [Fact]
    public void A_method_that_checks_or_that_is_not_labelled_is_wrong_and_one_that_throws_something_else_is_neither()
    {
        UsageResult result = UsageScorer.Score(Crash(1), Customer, Said(["Shop.Invoice.Check", "Shop.Invoice.Refuse", "Shop.Report.Write"], ["Shop.Order..ctor"], ["Shop.Import.Open"]));

        Assert.Equal(["Shop.Invoice.Check", "Shop.Report.Write"], result.Wrong);
        Assert.Equal(["Shop.Order.Close"], result.SettersMissed);
        Assert.Equal(["Shop.Order.Close", "Shop.Import.Read"], result.WritersMissed);
        Assert.Equal(["Shop.Import.Open"], result.MakersWrong);
    }

    [Fact]
    public void The_code_is_that_of_the_finding_with_the_exception_of_the_thread()
    {
        CaseLabels labels = Labels("crash-usages-debug.net11.0", []) with { Facts = new FactsLabel { Crashes = [Crash(4), Crash(5), Crash(4) with { Usages = null }] } };
        AnalysisReport report = Report([], [Finding("F1", "DM0016", "missing-value") with { EvidenceIds = ["E1", "E2"] }]) with
        {
            Evidence = new Dictionary<string, Evidence>
            {
                ["E1"] = new MemberUsageEvidence { Title = "Code that sets and uses Shop.Order.Customer", Usage = Said(["Shop.Invoice.Print"], [], []) },
                ["E2"] = Thrown(4),
                ["E3"] = Thrown(5),
            },
        };

        IReadOnlyList<CrashResult> results = CaseScorer.Score(labels, report).Crashes;

        Assert.Equal([false, true, null], results.Select(static r => r.Usage?.Silent));
        Assert.Equal(["Shop.Invoice.Print"], results[0].Usage!.Reported);
    }

    [Fact]
    public void A_summary_counts_methods_and_keeps_held_out_programs_apart()
    {
        MemberUsage most = Said(["Shop.Invoice.Print", "Shop.Invoice.Check"], ["Shop.Order.Close"], ["Shop.Import.Read"]);
        EvaluationReport report = Evaluator.Summarize(
            [Case("crash-usages-debug.net11.0", Result("a", most), Result("b", null), Result("c", most) with { HeldOut = true }, Result("d", most) with { Usage = null }), Case("deadlock.net11.0")], [], Tool);

        UsageAccuracy development = report.Usages!.Development;
        Assert.Equal((2, 1), (development.Crashes, development.Silent));
        Assert.Equal((new Ratio(1, 4), new Ratio(1, 2), new Ratio(1, 4), new Ratio(2, 4)), (development.Use, development.WrongUse, development.Setter, development.Writer));
        Assert.Equal((1, new Ratio(1, 2)), (report.Usages.HeldOut.Crashes, report.Usages.HeldOut.Use));
        Assert.Equal(["crash-usages-debug"], report.Usages.Slices.Select(static s => s.Scenario));
        Assert.Null(Evaluator.Summarize([Case("crash-programs-debug.net11.0", Result("d", most) with { Usage = null })], [], Tool).Usages);

        using var output = new StringWriter();
        MarkdownReport.Write(report, output);
        string markdown = output.ToString().ReplaceLineEndings("\n");
        Assert.Contains("| held out | crash-usages-debug | linux | net11.0 | 50% (1/2; 9–91%) | 50% (1/2; 9–91%) | 50% (1/2; 9–91%) | 100% (2/2; 34–100%) | 0% (0/1; 0–79%) | 0 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| crash-usages-debug.net11.0 | a | Shop.Cache.Load | Shop.Invoice.Check | Shop.Order..ctor |  |  |\n", markdown, StringComparison.Ordinal);

        static CaseResult Case(string id, params CrashResult[] crashes) => CaseScorer.Score(Labels(id, []), Report([], [])) with { Crashes = crashes };

        static CrashResult Result(string program, MemberUsage? said) => new()
        {
            Program = program,
            HeldOut = false,
            Trap = false,
            Verdict = CrashVerdict.Right,
            OriginFound = true,
            Expression = "order.Customer",
            Named = [],
            Unexpected = [],
            Comparison = null,
            Usage = UsageScorer.Score(Crash(1), Customer, said),
        };
    }

    private static CrashLabel Crash(int thread) => new("order-discount", HeldOut: false, new CrashThreadLabel(thread), "null", [])
    {
        ExceptionType = NullReference,
        Method = "Shop.Totals.Discount",
        Usages = Customer,
    };

    private static MemberUsage Said(string[] uses, string[] sets, string[] creations) => new()
    {
        Member = "Shop.Order.Customer",
        Kind = MemberKind.Field,
        Type = "Shop.Customer",
        Parameters = null,
        Module = "Shop.dll",
        MetadataToken = "0x04000001",
        Missing = MissingValue.Null,
        Sets = new MemberSets(sets.Length, 0, 0, Truncated: false, [.. sets.Select(static m => new MemberSet { Method = m, Module = "Shop.dll", MetadataToken = "0x06000001", ILOffset = 0, Source = null, Expression = null, Clears = false, InConstructor = false, Parameter = null })]),
        Creations = new MemberCreations(creations.Length, 0, Truncated: false, [.. creations.Select(static m => new MemberCreation { Method = m, Module = "Shop.dll", MetadataToken = "0x06000002", ILOffset = 0, Source = null, Type = "Shop.Order", Sometimes = false })]),
        Uses = new MemberUses(uses.Length, 0, Truncated: false, [.. uses.Select(static m => new MemberUse { Method = m, Module = "Shop.dll", MetadataToken = "0x06000003", ILOffset = 0, Source = null, Expression = "order.Customer", Kind = MemberUseKind.Dereferenced, Target = null })]),
        CountReaders = uses.Length,
        NotFollowed = [],
        CountModules = 1,
        ModulesNotRead = [],
    };
}
