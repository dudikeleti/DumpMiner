// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Evaluation;
using static DumpMiner.Tests.Evaluation.Build;

namespace DumpMiner.Tests.Evaluation;

public sealed class ComparisonScorerTests
{
    private const string Order = "Shop.Order";

    private static readonly ComparisonLabel Orders = new(Elements: false, Objects: 420, Missing: 3, ObjectsWithField: 500, MissingWithField: 80, [new TraitLabel("value", "Source", 3, 5)]) { Type = Order };

    private static readonly ComparisonLabel Nothing = new(Elements: false, 0, 0, 0, 0, []);

    [Fact]
    public void The_numbers_and_the_traits_of_the_label_are_right()
    {
        ComparisonResult result = ComparisonScorer.Score(Orders, Said(420, 3, Trait("Source", 3, 5)));

        Assert.Equal((false, ComparisonVerdict.Right), (result.Trap, result.Verdict));
        Assert.Equal(["value Source"], result.Traits);
        Assert.Equal(["value Source"], result.Found);
        Assert.Empty(result.Mistakes);
    }

    [Fact]
    public void A_wrong_number_and_a_trait_without_a_label_are_wrong_beside_a_right_one()
    {
        Assert.Equal(["There are 420 objects, not 421."], Mistakes(Said(421, 3, Trait("Source", 3, 5))));
        Assert.Equal(["There are 3 objects without the value, not 4."], Mistakes(Said(420, 4, Trait("Source", 3, 5))));
        Assert.Equal(["The field of 1 objects was not read."], Mistakes(Said(420, 3, Trait("Source", 3, 5)) with { CountNotRead = 1 }));
        Assert.Equal(["They do not share value Total."], Mistakes(Said(420, 3, Trait("Source", 3, 5), Trait("Total", 3, 0))));
        Assert.Equal(["value Source is shared by 3 and 5 others, not by 3 and 6."], Mistakes(Said(420, 3, Trait("Source", 3, 6))));
        Assert.Equal(["It compared with type of Shop.Cart."], Mistakes(Said(420, 3, Trait("Source", 3, 5)) with { Type = "Shop.Cart" }));
        Assert.Equal(["It compared with elements of Shop.Order."], Mistakes(Said(420, 3, Trait("Source", 3, 5)) with { Compared = ComparedGroup.Elements }));

        static IReadOnlyList<string> Mistakes(ValueComparisonEvidence said)
        {
            ComparisonResult result = ComparisonScorer.Score(Orders, said);
            Assert.Equal(ComparisonVerdict.Wrong, result.Verdict);
            return result.Mistakes;
        }
    }

    [Fact]
    public void A_trait_that_was_not_found_is_incomplete_and_no_comparison_is_silent()
    {
        ComparisonResult without = ComparisonScorer.Score(Orders, Said(420, 3));

        Assert.Equal(ComparisonVerdict.Incomplete, without.Verdict);
        Assert.Empty(without.Found);
        Assert.Equal(ComparisonVerdict.Silent, ComparisonScorer.Score(Orders, null).Verdict);
    }

    [Fact]
    public void Every_object_with_the_field_is_incomplete_with_the_numbers_of_those_and_wrong_with_others()
    {
        ValueComparisonEvidence wider = Said(500, 80) with { Type = "Shop.Entity", Compared = ComparedGroup.DerivedTypes };

        Assert.Equal(ComparisonVerdict.Incomplete, ComparisonScorer.Score(Orders, wider).Verdict);
        Assert.Equal(ComparisonVerdict.Wrong, ComparisonScorer.Score(Orders, wider with { Count = 420, CountMissing = 3 }).Verdict);
        Assert.Equal(ComparisonVerdict.Wrong, ComparisonScorer.Score(Orders, Said(500, 80)).Verdict);
    }

    [Fact]
    public void Of_a_trap_any_comparison_is_wrong_and_none_is_right()
    {
        ComparisonResult compared = ComparisonScorer.Score(Nothing, Said(420, 3));

        Assert.Equal((true, ComparisonVerdict.Wrong), (compared.Trap, compared.Verdict));
        Assert.Equal((true, ComparisonVerdict.Silent), ComparisonScorer.Score(Nothing, null) is var silent ? (silent.Trap, silent.Verdict) : default);
    }

    [Fact]
    public void The_comparison_of_a_crash_is_in_the_finding_with_the_exception_of_its_thread()
    {
        CrashLabel[] crashes = [Crash(4, Orders), Crash(5, Orders), Crash(6, Nothing), Crash(7, null)];
        CaseLabels labels = Labels("crash-comparisons-debug.net11.0", []) with { Facts = new FactsLabel { Crashes = crashes } };
        AnalysisReport report = Report([], [Finding("F1", "DM0015", "missing-value") with { EvidenceIds = ["E1", "E2"] }]) with
        {
            Evidence = new Dictionary<string, Evidence> { ["E1"] = Said(420, 3, Trait("Source", 3, 5)), ["E2"] = Thrown(4), ["E3"] = Thrown(5), ["E4"] = Thrown(6), ["E5"] = Thrown(7) },
        };

        Assert.Equal([ComparisonVerdict.Right, ComparisonVerdict.Silent, ComparisonVerdict.Silent, null], CaseScorer.Score(labels, report).Crashes.Select(static c => c.Comparison?.Verdict));

        static ExceptionEvidence Thrown(int thread) => new()
        {
            Title = "An exception",
            Thread = new ThreadRef { ManagedThreadId = thread, OSThreadId = 1 },
            Exception = new ExceptionDetail { Address = "0x2", Type = "System.NullReferenceException", HResult = 0, Frames = [], FrameCount = 0, FrameCountIsLowerBound = false, FaultingValue = null },
        };
    }

    [Fact]
    public void The_report_adds_up_the_comparisons_and_lists_those_that_were_not_right()
    {
        CrashResult right = Result("a", Orders, Said(420, 3, Trait("Source", 3, 5)));
        CrashResult unknown = Result("b", Orders, null) with { OriginFound = false };
        CrashResult[] crashes =
        [
            right,
            unknown,
            Result("c", Orders, Said(420, 3)),
            Result("d", Nothing, null),
            Result("e", Nothing, Said(2, 1)),
            Result("f", Orders, null) with { HeldOut = true },
            Result("g", null, null),
        ];
        EvaluationReport report = Evaluator.Summarize([Case("crash-comparisons-debug.net11.0", crashes), Case("deadlock.net11.0")], [], Tool);
        ComparisonEvaluation comparisons = report.Comparisons!;

        ComparisonAccuracy development = comparisons.Development;
        Assert.Equal((3, 2, 1, 1, 1, 1), (development.Crashes, development.Traps, development.Right, development.Incomplete, development.Wrong, development.Silent));
        Assert.Equal((new Ratio(1, 3), new Ratio(1, 5), new Ratio(1, 2)), (development.RightComparison, development.WrongComparison, development.Trait));
        Assert.Equal((1, 0, 1), (comparisons.HeldOut.Crashes, comparisons.HeldOut.Right, comparisons.HeldOut.Silent));
        Assert.Equal(["crash-comparisons-debug"], comparisons.Slices.Select(static s => s.Scenario));
        Assert.Null(Evaluator.Summarize([Case("crash-programs-debug.net11.0", Result("g", null, null))], [], Tool).Comparisons);

        using var output = new StringWriter();
        MarkdownReport.Write(report, output);
        string markdown = output.ToString().ReplaceLineEndings("\n");
        Assert.Contains("| development | crash-comparisons-debug | linux | net11.0 | 33% (1/3; 6–79%) | 20% (1/5; 4–62%) | 50% (1/2; 9–91%) | 1 | 1 | 2 |", markdown, StringComparison.Ordinal);
        Assert.Contains(
            "| crash-comparisons-debug.net11.0 | b | silent | value Source |  |  |\n"
                + "| crash-comparisons-debug.net11.0 | c | incomplete | value Source |  |  |\n"
                + "| crash-comparisons-debug.net11.0 | e | wrong (trap) |  |  | There is nothing to compare. |\n",
            markdown,
            StringComparison.Ordinal);

        static CaseResult Case(string id, params CrashResult[] crashes) => CaseScorer.Score(Labels(id, []), Report([], [])) with { Crashes = crashes };

        static CrashResult Result(string program, ComparisonLabel? label, ValueComparisonEvidence? said) => new()
        {
            Program = program,
            HeldOut = false,
            Trap = false,
            Verdict = CrashVerdict.Right,
            OriginFound = true,
            Expression = "order.Customer",
            Named = [],
            Unexpected = [],
            Comparison = label is null ? null : ComparisonScorer.Score(label, said),
        };
    }

    private static CrashLabel Crash(int thread, ComparisonLabel? comparison) => new("order-discount", HeldOut: false, new CrashThreadLabel(thread), "null", []) { Comparison = comparison };

    private static SharedTrait Trait(string field, long count, long others) => new() { Kind = TraitKind.Value, Field = field, Value = null, Count = count, CountOfOthers = others, Used = true };

    private static ValueComparisonEvidence Said(long count, long missing, params SharedTrait[] traits) => new()
    {
        Title = "Objects without a value",
        Missing = MissingValue.Null,
        Field = Order + ".Customer",
        Type = Order,
        Compared = ComparedGroup.Type,
        Count = count,
        CountMissing = missing,
        CountNotRead = 0,
        Used = [],
        Traits = traits,
        NoTraits = null,
        Query = null,
    };
}
