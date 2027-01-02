// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Evaluation;
using static DumpMiner.Tests.Evaluation.Build;

namespace DumpMiner.Tests.Evaluation;

public sealed class CrashScorerTests
{
    private const string Method = "Shop.Pricing.DiscountFor";

    private static readonly CrashLabel OrderDiscount = Crash(
        new CrashSourceLabel("local", "customer") { Method = Method },
        new CrashSourceLabel("field", "Shop.Order.Customer") { Key = true });

    [Fact]
    public void Naming_the_labelled_place_is_right_with_or_without_the_variable_on_the_way()
    {
        CrashResult whole = CrashScorer.Score(OrderDiscount, Value(Local("customer"), Field("Shop.Order.Customer")));
        CrashResult optimized = CrashScorer.Score(OrderDiscount, Value(Field("Shop.Order.Customer")));

        Assert.Equal((CrashVerdict.Right, true), (whole.Verdict, whole.OriginFound));
        Assert.Equal((CrashVerdict.Right, true), (optimized.Verdict, optimized.OriginFound));
        Assert.Equal(["local customer of Shop.Pricing.DiscountFor", "field Shop.Order.Customer"], whole.Named);
        Assert.Empty(whole.Unexpected);
    }

    [Fact]
    public void Naming_a_place_that_held_a_value_is_wrong_even_beside_the_labelled_one()
    {
        CrashResult result = CrashScorer.Score(OrderDiscount, Value(Field("Shop.Order.Customer"), Field("Shop.Order.Lines")));

        Assert.Equal((CrashVerdict.Wrong, false), (result.Verdict, result.OriginFound));
        Assert.Equal(["field Shop.Order.Lines"], result.Unexpected);
    }

    [Fact]
    public void Naming_a_zero_where_a_null_was_is_wrong()
    {
        FaultingValue zero = Value(Field("Shop.Order.Customer")) with { Missing = MissingValue.Zero };

        Assert.Equal(CrashVerdict.Wrong, CrashScorer.Score(OrderDiscount, zero).Verdict);
    }

    [Fact]
    public void Naming_only_the_variable_is_incomplete_and_naming_nothing_is_silent()
    {
        CrashResult variable = CrashScorer.Score(OrderDiscount, Value(Local("customer")));
        CrashResult nothing = CrashScorer.Score(OrderDiscount, null);

        Assert.Equal((CrashVerdict.Incomplete, false, "order.Customer"), (variable.Verdict, variable.OriginFound, variable.Expression));
        Assert.Equal((CrashVerdict.Silent, false, null), (nothing.Verdict, nothing.OriginFound, nothing.Expression));
    }

    [Fact]
    public void An_element_without_its_index_is_incomplete_and_one_of_another_collection_is_wrong()
    {
        CrashLabel label = Crash(new CrashSourceLabel("element", "Shop.Basket.Items[2]") { Key = true });

        Assert.Equal(CrashVerdict.Right, Verdict("Shop.Basket.Items[2]"));
        Assert.Equal(CrashVerdict.Incomplete, Verdict("Shop.Basket.Items[?]"));
        Assert.Equal(CrashVerdict.Wrong, Verdict("Shop.Basket.Items[1]"));
        Assert.Equal(CrashVerdict.Wrong, Verdict("Shop.Basket.Gifts[?]"));

        CrashVerdict Verdict(string name) => CrashScorer.Score(label, Value(new ValueSource { Kind = ValueSourceKind.Element, Name = name })).Verdict;
    }

    [Fact]
    public void An_element_with_a_part_of_its_indexes_is_incomplete_and_one_with_another_index_is_wrong()
    {
        CrashLabel label = Crash(new CrashSourceLabel("element", "Shop.Hall.Seats[2, 0]") { Key = true });

        Assert.Equal(CrashVerdict.Right, Verdict("Shop.Hall.Seats[2, 0]"));
        Assert.Equal(CrashVerdict.Incomplete, Verdict("Shop.Hall.Seats[?, 0]"));
        Assert.Equal(CrashVerdict.Incomplete, Verdict("Shop.Hall.Seats[2, ?]"));
        Assert.Equal(CrashVerdict.Incomplete, Verdict("Shop.Hall.Seats[?]"));
        Assert.Equal(CrashVerdict.Wrong, Verdict("Shop.Hall.Seats[?, 1]"));
        Assert.Equal(CrashVerdict.Wrong, Verdict("Shop.Hall.Seats[?, 0, 0]"));
        Assert.Equal(CrashVerdict.Wrong, Verdict("Shop.Hall.Rows[?, 0]"));

        CrashVerdict Verdict(string name) => CrashScorer.Score(label, Value(new ValueSource { Kind = ValueSourceKind.Element, Name = name })).Verdict;
    }

    [Fact]
    public void A_property_that_only_reads_the_labelled_field_is_incomplete_and_any_other_method_is_wrong()
    {
        CrashLabel label = Crash(new CrashSourceLabel("field", "Shop.Order.Customer") { Key = true, ReadBy = ["Shop.Order.get_Customer", "Shop.Order.get_Buyer"] });

        Assert.Equal((CrashVerdict.Incomplete, false), Score("Shop.Order.get_Customer"));
        Assert.Equal((CrashVerdict.Incomplete, false), Score("Shop.Order.get_Buyer"));
        Assert.Equal((CrashVerdict.Wrong, false), Score("Shop.Order.get_Seller"));
        Assert.Equal((CrashVerdict.Wrong, false), Score("Shop.Order.FindCustomer"));

        (CrashVerdict, bool) Score(string method) =>
            CrashScorer.Score(label, Value(new ValueSource { Kind = ValueSourceKind.Return, Name = method })) is var result ? (result.Verdict, result.OriginFound) : default;
    }

    [Theory]
    [InlineData("System.Collections.Generic.List<T>.get_Item", CrashVerdict.Incomplete)]
    [InlineData("System.Collections.Generic.List<T>+Enumerator.get_Current", CrashVerdict.Incomplete)]
    [InlineData("System.Collections.Generic.List<T>.Find", CrashVerdict.Wrong)]
    [InlineData("Shop.Basket.get_Item", CrashVerdict.Wrong)]
    public void What_a_collection_of_the_library_returned_is_an_element_of_some_collection(string method, CrashVerdict verdict)
    {
        CrashLabel label = Crash(new CrashSourceLabel("element", "Shop.Basket.Items[2]") { Key = true });

        Assert.Equal(verdict, CrashScorer.Score(label, Value(new ValueSource { Kind = ValueSourceKind.Return, Name = method })).Verdict);
    }

    [Fact]
    public void A_variable_counts_only_in_its_method_or_in_the_caller_the_method_is_compiled_into()
    {
        CrashLabel label = Crash(new CrashSourceLabel("local", "customer") { Method = Method, Key = true }) with { InlinedInto = "Shop.Pricing.Total" };

        Assert.Equal(CrashVerdict.Right, Verdict(Method));
        Assert.Equal(CrashVerdict.Right, Verdict("Shop.Pricing.Total"));
        Assert.Equal(CrashVerdict.Wrong, Verdict("Shop.Pricing.Print"));

        CrashVerdict Verdict(string method) => CrashScorer.Score(label, Value(Local("customer") with { Method = method })).Verdict;
    }

    [Fact]
    public void A_property_and_another_labelled_name_are_the_same_place()
    {
        CrashLabel label = Crash(new CrashSourceLabel("field", "Shop.Bag.Count") { Key = true, OrAs = [new("return", "Shop.Bag.get_Count")] });

        Assert.Equal(CrashVerdict.Right, CrashScorer.Score(label, Value(Field("Shop.Bag._count") with { Property = "Count" })).Verdict);
        Assert.Equal(CrashVerdict.Right, CrashScorer.Score(label, Value(new ValueSource { Kind = ValueSourceKind.Return, Name = "Shop.Bag.get_Count" })).Verdict);
        Assert.Equal(CrashVerdict.Wrong, CrashScorer.Score(label, Value(Field("Shop.Bag._count"))).Verdict);
    }

    [Fact]
    public void A_value_that_no_place_held_is_right_by_its_expression()
    {
        CrashLabel label = Crash() with { Expression = "order.Customer" };

        CrashResult right = CrashScorer.Score(label, Value());

        Assert.Equal((false, CrashVerdict.Right, true), (right.Trap, right.Verdict, right.OriginFound));
        Assert.Equal(CrashVerdict.Wrong, CrashScorer.Score(label, Value(Local("customer"))).Verdict);
        Assert.Equal(CrashVerdict.Wrong, CrashScorer.Score(label with { Expression = "(first - second)" }, Value()).Verdict);
        Assert.Equal((CrashVerdict.Silent, false), (CrashScorer.Score(label, null).Verdict, CrashScorer.Score(label, null).OriginFound));
    }

    [Fact]
    public void Of_a_trap_any_value_is_wrong_and_none_is_right()
    {
        CrashLabel trap = Crash() with { Value = "none" };

        CrashResult named = CrashScorer.Score(trap, Value());

        Assert.Equal((true, CrashVerdict.Wrong), (named.Trap, named.Verdict));
        Assert.Equal(CrashVerdict.Silent, CrashScorer.Score(trap, null).Verdict);
    }

    [Fact]
    public void The_report_adds_up_the_crashes_of_each_scenario_and_keeps_held_out_programs_apart()
    {
        CaseResult[] cases =
        [
            Case("crash-programs-debug.net11.0", Score(OrderDiscount, Field("Shop.Order.Customer")), Score(OrderDiscount with { HeldOut = true })),
            Case("crash-programs-hot.net11.0", Score(OrderDiscount, Local("customer")), Score(Crash() with { Value = "none" }, Local("x"))),
            Case("deadlock.net11.0"),
        ];

        FaultingValueEvaluation values = Evaluator.Summarize(cases, [], Tool).FaultingValues!;

        Assert.Equal((2, 1, 1, 1, 1), (values.Development.Crashes, values.Development.Traps, values.Development.Right, values.Development.Incomplete, values.Development.Wrong));
        Assert.Equal((new Ratio(1, 2), new Ratio(1, 3)), (values.Development.RightValue, values.Development.WrongValue));
        Assert.Equal((1, 0, 1), (values.HeldOut.Crashes, values.HeldOut.Right, values.HeldOut.Silent));
        Assert.Equal(["crash-programs-debug", "crash-programs-hot"], values.Slices.Select(s => s.Scenario));
        Assert.Equal((1, 0), (values.Slices[0].Development.Right, values.Slices[1].Development.Right));

        static CrashResult Score(CrashLabel label, params ValueSource[] named) => CrashScorer.Score(label, named.Length == 0 ? null : Value(named));
    }

    [Fact]
    public void A_corpus_without_labelled_crashes_has_no_such_section() => Assert.Null(Evaluator.Summarize([Case("deadlock.net11.0")], [], Tool).FaultingValues);

    [Fact]
    public void The_value_of_a_crash_comes_from_the_evidence_of_its_thread()
    {
        CaseLabels labels = Labels("crash-programs-debug.net11.0", []) with { Facts = new FactsLabel { Crashes = [OrderDiscount, OrderDiscount with { Thread = new(5) }] } };
        AnalysisReport report = Report([], []) with { Evidence = new Dictionary<string, Evidence> { ["E1"] = Thrown(4, Value(Field("Shop.Order.Customer"))), ["E2"] = Thrown(5, null) } };

        Assert.Equal([CrashVerdict.Right, CrashVerdict.Silent], CaseScorer.Score(labels, report).Crashes.Select(c => c.Verdict));

        static ExceptionEvidence Thrown(int thread, FaultingValue? value) => new()
        {
            Title = "An exception",
            Thread = new ThreadRef { ManagedThreadId = thread, OSThreadId = 1 },
            Exception = new ExceptionDetail { Address = "0x2", Type = "System.NullReferenceException", HResult = 0, Frames = [], FrameCount = 0, FrameCountIsLowerBound = false, FaultingValue = value },
        };
    }

    [Fact]
    public void A_search_that_ended_with_an_error_is_no_silent_answer()
    {
        CounterEvidence failed = new() { Title = "The search ended with an error", Name = CounterEvidence.FailedSearches, Value = 2, Unit = CounterUnit.Count };
        AnalysisReport report = Report([], []) with { Evidence = new Dictionary<string, Evidence> { ["E1"] = failed, ["E2"] = failed with { Value = 1 } } };
        CaseResult result = CaseScorer.Score(Labels("crash-programs-debug.net11.0", []), report) with { Crashes = [CrashScorer.Score(OrderDiscount, null)] };

        Assert.Equal(3, result.FailedSearches);
        Assert.False(result.Finished());
        Assert.True((result with { FailedSearches = 0 }).Finished());

        using var output = new StringWriter();
        MarkdownReport.Write(Evaluator.Summarize([result], [], Tool), output);
        Assert.Contains("### Failed searches\n", output.ToString().ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("| crash-programs-debug.net11.0 | 3 |\n", output.ToString().ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_report_lists_the_crashes_that_were_not_named_right()
    {
        CaseResult[] cases =
        [
            Case(
                "crash-programs-debug.net11.0",
                CrashScorer.Score(OrderDiscount, Value(Local("customer"), Field("Shop.Order.Customer"))),
                CrashScorer.Score(OrderDiscount with { Program = "half" }, Value(Local("customer"))),
                CrashScorer.Score(OrderDiscount with { Program = "other" }, Value(Field("Shop.Order.Lines"))),
                CrashScorer.Score(Crash() with { Program = "trap", Value = "none" }, null)),
        ];

        using var output = new StringWriter();
        MarkdownReport.Write(Evaluator.Summarize(cases, [], Tool), output);
        string markdown = output.ToString().ReplaceLineEndings("\n");

        Assert.Contains("| development | crash-programs-debug | linux | net11.0 | 33% (1/3; 6–79%) | 25% (1/4; 5–70%) | 33% (1/3; 6–79%) | 1 | 0 | 1 |", markdown, StringComparison.Ordinal);
        Assert.Contains(
            "| --- | --- | --- | --- | --- | --- |\n"
                + "| crash-programs-debug.net11.0 | half | incomplete | order.Customer | local customer of Shop.Pricing.DiscountFor |  |\n"
                + "| crash-programs-debug.net11.0 | other | wrong | order.Customer | field Shop.Order.Lines | field Shop.Order.Lines |\n\n",
            markdown,
            StringComparison.Ordinal);
        Assert.DoesNotContain("held out |", markdown, StringComparison.Ordinal);
    }

    private static CaseResult Case(string id, params CrashResult[] crashes) => CaseScorer.Score(Labels(id, []), Report([], [])) with { Crashes = crashes };

    private static CrashLabel Crash(params CrashSourceLabel[] sources) => new("order-discount", HeldOut: false, new CrashThreadLabel(4), "null", sources);

    private static ValueSource Local(string name) => new() { Kind = ValueSourceKind.Local, Name = name, Method = Method };

    private static ValueSource Field(string name) => new() { Kind = ValueSourceKind.Field, Name = name };

    private static FaultingValue Value(params ValueSource[] sources) => new()
    {
        Missing = MissingValue.Null,
        Expression = "order.Customer",
        Method = Method,
        Sources = sources,
        Basis = [FaultingValueBasis.Read],
        SetSince = false,
    };
}
