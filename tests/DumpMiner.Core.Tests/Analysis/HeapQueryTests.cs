// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

/// <summary>The query format: what is read, what is refused, and that the refusal says what to write instead.</summary>
public sealed class HeapQueryTests
{
    private const string Orders = """{ "from": { "type": "Shop.Order" }""";

    [Fact]
    public void A_query_is_read_with_its_defaults_and_written_without_them()
    {
        HeapQuery query = HeapQuery.Parse(Orders + """, "where": [{ "field": "Status", "op": "eq", "value": "Paid" }] }""");

        Assert.Equal(new HeapQuerySource { Type = "Shop.Order", Derived = false, Liveness = Liveness.Live, Generation = null }, query.From);
        HeapQueryCondition condition = Assert.Single(query.Where!);
        Assert.Equal(new HeapQueryCondition { Field = "Status", Op = QueryOperator.Eq, Value = QueryLiteral.Of("Paid"), IgnoreCase = false }, condition);
        Assert.False(query.IsGrouped);
        Assert.Equal(
            """{"from":{"type":"Shop.Order"},"where":[{"field":"Status","op":"eq","value":"Paid"}]}""",
            JsonSerializer.Serialize(JsonDocument.Parse(query.ToJson())));
    }

    [Fact]
    public void A_condition_keeps_its_first_operator_and_its_null_when_written()
    {
        HeapQuery query = HeapQuery.Parse(Orders + """, "where": [{ "field": "Total", "op": "eq", "value": null }] }""");

        Assert.Contains("\"op\": \"eq\"", query.ToJson(), StringComparison.Ordinal);
        Assert.Contains("\"value\": null", query.ToJson(), StringComparison.Ordinal);
        Assert.Equal(query.Where, HeapQuery.Parse(query.ToJson()).Where);
    }

    [Fact]
    public void A_file_names_its_schema_and_is_read_back()
    {
        HeapQuery query = HeapQuery.Parse(Orders + """, "description": "Köln \"東\"" }""");

        string file = query.ToFile();

        Assert.Contains("\"$schema\": \"https://raw.githubusercontent.com/dudikeleti/DumpMiner/master/schemas/", file, StringComparison.Ordinal);
        Assert.Contains("Köln", file, StringComparison.Ordinal);
        Assert.Equal(query, HeapQuery.Parse(file));
    }

    [Theory]
    [InlineData("""{ "from": """, "This is not a heap query")]
    [InlineData("""[]""", "is a JSON object")]
    [InlineData("""null""", "is a JSON object")]
    [InlineData(Orders + """, "check": { "max": 5 } }""", "no \"check\" in a query. It knows name, description, from, where, groupBy, minCount, sum, orderBy, descending, show, holders.")]
    [InlineData("""{ "from": { "type": "A", "live": true } }""", "no \"live\" in from. It knows type, derived, liveness, generation.")]
    [InlineData(Orders + """, "where": [{ "field": "A", "op": "eq", "value": 1, "or": [] }] }""", "no \"or\" in a condition of where. It knows field, op, value, ignoreCase.")]
    [InlineData(Orders + """, "where": [{ "field": "A", "value": 1 }] }""", "\"op\" is missing in a condition of where, which needs field, op, value.")]
    [InlineData(Orders + """, "where": [{ "field": "A", "op": "like", "value": 1 }] }""", "op is \"like\", which this version of DumpMiner does not know. It knows eq, ne, lt, le, gt, ge, contains, starts-with, ends-with, same-as.")]
    [InlineData("""{ "from": { "type": "A", "liveness": "young" } }""", "It knows live, dead, all.")]
    [InlineData("""{ "from": { "type": "A", "generation": "gen3" } }""", "It knows gen0, gen1, gen2, large, pinned, frozen.")]
    [InlineData(Orders + """, "minCount": "3" }""", "$.minCount")]
    [InlineData(Orders + """, "sum": "A", "sum": "B" }""", "This is not a heap query")]
    public void What_this_version_cannot_answer_is_refused_with_what_it_can(string json, string says)
    {
        var refused = Assert.Throws<ArgumentException>(() => HeapQuery.Parse(json));

        Assert.Contains(says, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ }""", "names no type and no condition")]
    [InlineData("""{ "from": { "type": " " } }""", "from.type is empty")]
    [InlineData("""{ "from": { "derived": true }, "where": [{ "field": "A", "op": "eq", "value": 1 }] }""", "from.derived needs from.type")]
    [InlineData(Orders + """, "minCount": 2 }""", "minCount needs groupBy")]
    [InlineData(Orders + """, "groupBy": ["A"], "minCount": 0 }""", "minCount must be 1 or more")]
    [InlineData(Orders + """, "groupBy": ["A"], "show": ["B"] }""", "show does not go with groupBy")]
    [InlineData(Orders + """, "groupBy": ["A"], "orderBy": "size()" }""", "must be count, bytes or sum, not size()")]
    [InlineData(Orders + """, "groupBy": ["A"], "orderBy": "sum" }""", "orderBy sum needs sum")]
    [InlineData(Orders + """, "groupBy": ["A", "B", "C", "D", "E"] }""", "groupBy lists 5 values; at most 4")]
    [InlineData("""{ "from": { "type": "A", "liveness": "all" }, "holders": true }""", "holders needs live objects")]
    [InlineData(Orders + """, "show": ["Name."] }""", "Name. has a dot with no name beside it")]
    [InlineData(Orders + """, "show": ["Name..Length"] }""", "Name..Length has a dot with no name beside it")]
    [InlineData(Orders + """, "show": ["Customer.type().Name"] }""", "Customer.type().Name goes on after Customer.type(), a computed value")]
    [InlineData(Orders + """, "show": ["total()"] }""", "There is no computed value total(). The computed values are value(), size(), type(), ")]
    public void Parts_that_do_not_go_together_are_refused(string json, string says) =>
        Assert.Contains(says, Assert.Throws<ArgumentException>(() => HeapQuery.Parse(json)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("contains", "5", "needs text to look for")]
    [InlineData("starts-with", "\"\"", "needs text to look for")]
    [InlineData("lt", "null", "compare with null by eq or ne")]
    [InlineData("ge", "true", "compare with true or false by eq or ne")]
    [InlineData("same-as", "\"Paid\"", "same-as needs")]
    [InlineData("same-as", "5", "same-as needs")]
    public void A_condition_that_has_no_answer_for_any_value_is_refused(string op, string value, string says)
    {
        string json = $$"""{ "where": [{ "field": "A", "op": "{{op}}", "value": {{value}} }] }""";

        Assert.Contains(says, Assert.Throws<ArgumentException>(() => HeapQuery.Parse(json)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Too_many_conditions_and_too_long_a_text_are_refused()
    {
        HeapQueryCondition condition = new() { Field = "A", Op = QueryOperator.Eq, Value = QueryLiteral.Of(1) };

        HeapQuery.Validate(new HeapQuery { Where = [.. Enumerable.Repeat(condition, HeapQuery.MaxConditions)] });
        Assert.Throws<ArgumentException>(() => HeapQuery.Validate(new HeapQuery { Where = [.. Enumerable.Repeat(condition, HeapQuery.MaxConditions + 1)] }));
        Assert.Throws<ArgumentException>(() => HeapQuery.Validate(new HeapQuery { Where = [condition with { Value = QueryLiteral.Of(new string('a', 1025)) }] }));
        Assert.Throws<ArgumentException>(() => HeapQuery.Validate(new HeapQuery { Where = [condition], Show = [.. Enumerable.Repeat("A", HeapQuery.MaxShown + 1)] }));
    }

    [Theory]
    [InlineData("Status = Paid", "Status", QueryOperator.Eq, "\"Paid\"")]
    [InlineData("  Status   ==   Paid  ", "Status", QueryOperator.Eq, "\"Paid\"")]
    [InlineData("Status != null", "Status", QueryOperator.Ne, "null")]
    [InlineData("count() >= 1000", "count()", QueryOperator.Ge, "1000")]
    [InlineData("Total.Amount < 12.50", "Total.Amount", QueryOperator.Lt, "12.50")]
    [InlineData("Id > -3", "Id", QueryOperator.Gt, "-3")]
    [InlineData("Id <= 3", "Id", QueryOperator.Le, "3")]
    [InlineData("Gift eq true", "Gift", QueryOperator.Eq, "true")]
    [InlineData("Name = van der Berg", "Name", QueryOperator.Eq, "\"van der Berg\"")]
    [InlineData("Name = \"\"", "Name", QueryOperator.Eq, "\"\"")]
    [InlineData("Name = \"42\"", "Name", QueryOperator.Eq, "\"42\"")]
    [InlineData("Name = \"a \"", "Name", QueryOperator.Eq, "\"a \"")]
    [InlineData("Name starts-with 42", "Name", QueryOperator.StartsWith, "\"42\"")]
    [InlineData("Name STARTS-WITH true", "Name", QueryOperator.StartsWith, "\"true\"")]
    [InlineData("Name contains \"4 2\"", "Name", QueryOperator.Contains, "\"4 2\"")]
    [InlineData("Paid gt 2026-03-01T10:00:00Z", "Paid", QueryOperator.Gt, "\"2026-03-01T10:00:00Z\"")]
    [InlineData("Id = 007", "Id", QueryOperator.Eq, "\"007\"")]
    [InlineData("Next same-as 0x7f0012345678", "Next", QueryOperator.SameAs, "\"0x7f0012345678\"")]
    public void A_typed_condition_is_read_without_quotes(string typed, string field, QueryOperator op, string value)
    {
        HeapQueryCondition condition = HeapQueryCondition.Read(typed);

        Assert.Equal((field, op, value, false), (condition.Field, condition.Op, condition.Value.ToString(), condition.IgnoreCase));
    }

    [Theory]
    [InlineData("Status", "is not a condition")]
    [InlineData("Status =", "is not a condition")]
    [InlineData("Status=Paid", "is not a condition")]
    [InlineData("", "is not a condition")]
    [InlineData("Status ~ Paid", "has no operator ~. The operators are =, !=, <, <=, >, >= and eq, ne,")]
    [InlineData("Status 0 Paid", "has no operator 0")]
    [InlineData("Status unknown Paid", "has no operator unknown")]
    [InlineData("Status < true", "compare with true or false by eq or ne")]
    public void A_typed_text_that_is_no_condition_says_what_one_looks_like(string typed, string says) =>
        Assert.Contains(says, Assert.Throws<ArgumentException>(() => HeapQueryCondition.Read(typed)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("Status = 5", "Status = 5")]
    [InlineData("Status = \"5\"", "Status = \"5\"")]
    [InlineData("Status ne Paid", "Status != \"Paid\"")]
    [InlineData("count() ge 1e3", "count() >= 1e3")]
    [InlineData("Discount eq null", "Discount = null")]
    [InlineData("Gift != true", "Gift != true")]
    [InlineData("Name contains 42", "Name contains \"42\"")]
    [InlineData("Name starts-with \"van  der\\\" \\\\ \\u000a\"", "Name starts-with \"van  der\\\" \\\\ \\n\"")]
    [InlineData("<Current>k__BackingField = \" < 3 \"", "<Current>k__BackingField = \" < 3 \"")]
    [InlineData("Status same-as 0x7f3a2c020a18", "Status same-as \"0x7f3a2c020a18\"")]
    public void A_condition_is_written_as_it_is_read(string typed, string written)
    {
        HeapQueryCondition condition = HeapQueryCondition.Read(typed);

        Assert.Equal(written, condition.Write());
        Assert.Equal(condition, HeapQueryCondition.Read(condition.Write()));
    }

    [Fact]
    public void The_objects_of_a_group_match_what_the_query_asks_and_have_the_group_s_values()
    {
        HeapQuery query = new()
        {
            From = new HeapQuerySource { Type = "Shop.Order", Derived = true },
            Where = [HeapQueryCondition.Read("Gift = true")],
            GroupBy = ["Status", "Buyer"],
            MinCount = 3,
            Sum = "Units",
            OrderBy = "bytes",
        };

        HeapQuery? objects = query.ObjectsOf(Group(Value(QueryValueKind.Integer), Value(QueryValueKind.Null)));

        Assert.Equal(["Gift = true", "Status same-as \"0x10\"", "Buyer = null"], objects!.Where!.Select(static c => c.Write()));
        Assert.Equal((query.From, "Units", null, null), (objects.From, objects.Sum, objects.OrderBy, objects.MinCount));
        Assert.Equal(["Status", "Buyer"], objects.Show);
        HeapQuery.Validate(objects);

        // No condition finds the objects that have no such field, or whose value the dump lacks; nor does one more than a query takes.
        Assert.Null(query.ObjectsOf(Group(Value(QueryValueKind.Integer), Value(QueryValueKind.Absent))));
        Assert.Null(query.ObjectsOf(Group(Value(QueryValueKind.Unreadable), Value(QueryValueKind.Null))));
        Assert.Null((query with { Where = [.. Enumerable.Repeat(HeapQueryCondition.Read("Gift = true"), 15)] }).ObjectsOf(Group(Value(QueryValueKind.Null), Value(QueryValueKind.Null))));

        static HeapQueryGroup Group(params HeapQueryValue[] keys) => new(keys, new HeapQueryTotal(3, 72, null, null), "0x10");
        static HeapQueryValue Value(QueryValueKind kind) => new() { Kind = kind };
    }

    [Fact]
    public void Any_case_applies_only_to_text()
    {
        Assert.True(HeapQueryCondition.Read("Name = ab", ignoreCase: true).IgnoreCase);
        Assert.False(HeapQueryCondition.Read("Id = 3", ignoreCase: true).IgnoreCase);
        Assert.False(HeapQueryCondition.Read("Next same-as 0x10", ignoreCase: true).IgnoreCase);
    }

    [Theory]
    [InlineData("Status", "Status", null)]
    [InlineData("Customer.Address.City", "Customer.Address.City", null)]
    [InlineData("size()", "", "size()")]
    [InlineData("_items.count()", "_items", "count()")]
    public void A_path_is_fields_and_perhaps_a_computed_value(string text, string fields, string? function)
    {
        ValuePath path = ValuePath.Parse(text);

        Assert.Equal(fields, path.Fields);
        Assert.Equal(function, path.Function is { } computed ? ValuePath.NameOf(computed) : null);
        Assert.Equal(text, path.ToString());
    }
}
