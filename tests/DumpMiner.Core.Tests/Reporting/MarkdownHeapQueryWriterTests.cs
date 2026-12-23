// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Tests.Reporting;

public sealed class MarkdownHeapQueryWriterTests
{
    private static readonly HeapQuery s_paid = HeapQuery.Parse("""
        {"from":{"type":"Shop.Order"},"where":[{"field":"Status","op":"eq","value":"Paid"},{"field":"Note","op":"contains","value":"van","ignoreCase":true},{"field":"Units","op":"ge","value":3}],"show":["Status","Note"]}
        """);

    private static readonly HeapQueryObject s_order = new()
    {
        Address = "0x7f3a1c02d6e8",
        Type = "Shop.Order",
        Size = 1_048,
        Generation = ObjectGeneration.Gen2,
        Live = true,
        Values = [new HeapQueryValue { Kind = QueryValueKind.Integer, Text = "5", Member = "Paid" }, new HeapQueryValue { Kind = QueryValueKind.Text, Text = "for *van* Dijk", Length = 512 }],
    };

    [Theory]
    [InlineData("""{"from":{"type":"Shop.Order"}}""", "live objects of Shop.Order, largest size() first")]
    [InlineData("""{"from":{"type":"Shop.Order","derived":true,"liveness":"dead","generation":"gen2"},"orderBy":"Units","descending":false}""", "dead objects of Shop.Order and the types that derive from it in generation 2, smallest Units first")]
    [InlineData("""{"from":{"liveness":"all"},"where":[{"field":"count()","op":"gt","value":1000}]}""", "live and dead objects, where count() is more than 1000, largest size() first")]
    [InlineData("""{"from":{"type":"Shop.Order"},"where":[{"field":"Buyer","op":"ne","value":null}],"groupBy":["Status","TenantId"],"minCount":2000,"orderBy":"bytes"}""", "live objects of Shop.Order, where Buyer is not null, by Status and TenantId, from 2,000 objects, largest bytes first")]
    public void The_question_is_repeated_in_words(string query, string words) => Assert.Equal(words, MarkdownHeapQueryWriter.Describe(HeapQuery.Parse(query)));

    [Fact]
    public void Objects_are_listed_with_the_values_asked_for_and_what_was_left_out_is_said()
    {
        string markdown = Write(Report(s_paid) with
        {
            Result = Result(examined: 4_000, new HeapQueryTotal(1_200, 1_257_600, null, null)) with
            {
                DerivedNotExamined = 30,
                NotRead = 2,
                Objects = new HeapQueryObjects(1_200, 10, true, [s_order]),
            },
        });

        Assert.Contains("- Asked: live objects of Shop.Order, where Status is \"Paid\" and Note contains \"van\" in any case and Units is at least 3, largest size() first\n", markdown, StringComparison.Ordinal);
        Assert.Contains("- Not looked at: 30 live objects of types that derive from Shop.Order\n", markdown, StringComparison.Ordinal);
        Assert.Contains("- Not known: 2 objects that may match, because the dump lacks memory of a value the query compares\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\n1,200 of the 4,000 objects looked at match, 1.2 MiB (1,257,600 bytes) by themselves.\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\nListed: 1 of the 1,200 objects, from object 11.\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| Address | Status | Note | Size |\n| --- | --- | --- | ---: |\n| 0x7f3a1c02d6e8 | Paid (5) | \"for \\*van\\* Dijk\" (cut, 512 characters) | 1,048 |\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("## Their types", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Groups_are_listed_with_their_keys_their_sum_and_an_object_of_each()
    {
        HeapQuery query = HeapQuery.Parse("""{"from":{"type":"Shop.Order"},"groupBy":["TenantId","Buyer"],"minCount":2,"sum":"Units"}""");
        string markdown = Write(Report(query) with
        {
            Result = Result(examined: 90, new HeapQueryTotal(90, 4_320, new HeapQueryValue { Kind = QueryValueKind.Integer, Text = "1280" }, 88)) with
            {
                Groups = new HeapQueryGroups(40, 7, 0, true,
                [
                    new HeapQueryGroup(
                        [new HeapQueryValue { Kind = QueryValueKind.Null }, new HeapQueryValue { Kind = QueryValueKind.Object, Text = "0x7f3a1c02d718", Type = "Shop.Buyer" }],
                        new HeapQueryTotal(30, 1_440, new HeapQueryValue { Kind = QueryValueKind.Integer, Text = "900" }, 30),
                        "0x7f3a1c02d6e8"),
                ]),
            },
        });

        Assert.Contains("\n90 objects, 4.2 KiB (4,320 bytes) by themselves. Their Units adds up to 1280, over the 88 that have one.\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\nThey have 40 different combinations of values; 7 with at least 2 objects. Listed: 1 of the 7 groups, from group 1.\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| TenantId | Buyer | Objects | Bytes | Sum of Units | One of them |\n| --- | --- | ---: | ---: | ---: | --- |\n| null | 0x7f3a1c02d718 (Shop.Buyer) | 30 | 1,440 | 900 | 0x7f3a1c02d6e8 |\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Holders_and_types_have_tables_of_their_own()
    {
        HeapQuery query = HeapQuery.Parse("""{"where":[{"field":"disposed()","op":"eq","value":true}],"holders":true}""");
        string markdown = Write(Report(query) with
        {
            Result = Result(examined: 90, new HeapQueryTotal(2, 96, null, null)) with
            {
                Objects = new HeapQueryObjects(2, 0, false, [s_order with { Values = [], HeldBy = ["Shop.Archive._orders", "Shop.Cache.s_last"] }, s_order with { Values = [], HeldBy = [], Type = "Shop.OnlineOrder" }]),
                Types = new HeapQueryTypes(2, 0, false, [new HeapQueryType("Shop.Order", 1, 48), new HeapQueryType("Shop.OnlineOrder", 1, 48)]),
                Holders = new HeapQueryHolders(3, 0, true, [new HeapQueryHolder("Shop.Archive._orders", null, 1, 48), new HeapQueryHolder("Shop.Cache.s_last", RootKind.StaticField, 1, 48)]),
            },
        });

        Assert.Contains("| Address | Type | Size | Held by |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| 0x7f3a1c02d6e8 | Shop.Order | 1,048 | Shop.Archive.\\_orders, Shop.Cache.s\\_last |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| 0x7f3a1c02d6e8 | Shop.OnlineOrder | 1,048 |  |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| 1 | 48 | Shop.Archive.\\_orders |\n| 1 | 48 | Shop.Cache.s\\_last (static field) |\n\n1 more fields and roots are not listed.\n", markdown, StringComparison.Ordinal);
        Assert.Contains("## Their types\n\n| Objects | Bytes | Type |\n| ---: | ---: | --- |\n| 1 | 48 | Shop.Order |\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_list_of_live_and_dead_objects_says_which_are_live()
    {
        string markdown = Write(Report(HeapQuery.Parse("""{"from":{"type":"Shop.Order","liveness":"all"}}""")) with
        {
            Result = Result(examined: 1, new HeapQueryTotal(1, 48, null, null)) with { Objects = new HeapQueryObjects(1, 0, false, [s_order with { Values = [], Live = false }]) },
        });

        Assert.Contains("\n1 object, 48 bytes by itself.\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| Address | Size | Live |\n| --- | ---: | --- |\n| 0x7f3a1c02d6e8 | 1,048 | no |\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void An_answer_of_nothing_says_whether_there_was_anything_to_look_at()
    {
        string none = Write(Report(s_paid) with { Result = Result(examined: 4_000, new HeapQueryTotal(0, 0, null, null)) with { Objects = new HeapQueryObjects(0, 0, false, []) } });
        string misspelled = Write(Report(s_paid) with { Result = Result(examined: 0, new HeapQueryTotal(0, 0, null, null)) with { SimilarTypes = ["Shop.Sales.Order", "Shop.OrderLine"] } });

        Assert.Contains("\nNone of the 4,000 objects looked at matches.\n", none, StringComparison.Ordinal);
        Assert.DoesNotContain("| Address |", none, StringComparison.Ordinal);
        Assert.Contains("\nThere are no live objects of Shop.Order. Types with similar names: Shop.Sales.Order, Shop.OrderLine.\n", misspelled, StringComparison.Ordinal);
    }

    [Fact]
    public void A_report_without_a_heap_says_why()
    {
        string markdown = Write(Report(s_paid) with { Status = AnalysisStatus.Failed, ReasonCode = OutcomeReason.HeapNotInDump, Heap = null });

        Assert.Contains("- Status: failed, heap not in dump\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Measured in", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Fields_are_listed_with_what_they_hold()
    {
        var report = new FieldListReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = Tool,
            Dump = Dump,
            Status = AnalysisStatus.Complete,
            ReasonCode = null,
            Type = "Shop.Order",
            Derived = true,
            Path = null,
            Types = ["Shop.OnlineOrder", "Shop.Order"],
            SimilarTypes = null,
            Fields =
            [
                new QueryField { Name = "Status", Kinds = [QueryValueKind.Integer], Nullable = false, Members = ["Draft", "Paid"], Type = "Shop.OrderStatus", DeclaringType = "Shop.Order" },
                new QueryField { Name = "Key", Kinds = [QueryValueKind.Integer, QueryValueKind.Text], Nullable = true, Members = null, Type = "System.Object", DeclaringType = "Shop.Order" },
                new QueryField { Name = "Gift", Kinds = [], Nullable = true, Members = null, Type = "Shop.Gift", DeclaringType = "Shop.OnlineOrder" },
            ],
            ComputedValues = ["size()", "type()"],
            Timing = new FieldListTiming(3),
        };

        string markdown = Fields(report);

        Assert.Contains("\nTypes looked at: Shop.OnlineOrder, Shop.Order.\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| Status | integer: Draft, Paid | Shop.OrderStatus | Shop.Order |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| Key | integer or text or null | System.Object | Shop.Order |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| Gift | null in the objects looked at | Shop.Gift | Shop.OnlineOrder |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\nComputed values: size(), type().", markdown, StringComparison.Ordinal);
        Assert.Contains("the dump does not describe it. A type with a similar name: Shop.Order.\n", Fields(report with { Types = [], Fields = [], ComputedValues = [], SimilarTypes = ["Shop.Order"] }), StringComparison.Ordinal);
    }

    private static ToolInfo Tool => new() { Name = "DumpMiner", Version = "2.2.0-test" };

    private static DumpSummary Dump => new("/dumps/shop.dmp", DumpOS.Linux, "X64", []);

    private static HeapQueryReport Report(HeapQuery query) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = Tool,
        Dump = Dump,
        Status = AnalysisStatus.Complete,
        ReasonCode = null,
        Query = query,
        Heap = new LiveHeapTotals(4_000, 9_000_000, 12, 0),
        Result = null,
        Timing = new HeapQueryTiming(12.5),
    };

    private static HeapQueryResult Result(long examined, HeapQueryTotal matched) => new()
    {
        Examined = examined,
        DerivedNotExamined = null,
        SimilarTypes = null,
        NotRead = 0,
        Matched = matched,
        Types = new HeapQueryTypes(1, 0, false, [new HeapQueryType("Shop.Order", matched.Count, matched.Bytes)]),
        Objects = null,
        Groups = null,
        Holders = null,
    };

    private static string Write(HeapQueryReport report)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        MarkdownHeapQueryWriter.Write(report, writer);
        return writer.ToString();
    }

    private static string Fields(FieldListReport report)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        MarkdownFieldListWriter.Write(report, writer);
        return writer.ToString();
    }
}
