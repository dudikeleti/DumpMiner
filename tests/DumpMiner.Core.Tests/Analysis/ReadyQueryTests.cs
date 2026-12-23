// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

/// <summary>
/// The queries that come with DumpMiner as data: each can be filled in and asked, and says what to fill in. What they
/// find is checked against the corpus.
/// </summary>
public sealed class ReadyQueryTests
{
    public static TheoryData<string> Names => [.. ReadyQueries.All.Select(static q => q.Name)];

    [Fact]
    public void The_catalog_lists_every_file_of_the_queries_folder()
    {
        string[] files = [.. Directory.EnumerateFiles(RepositoryFiles.PathOf("queries"), "*.json").Select(static f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal)];

        Assert.Equal(files, QueryCatalog.Create().Queries.Select(static q => q.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>The app's page is tested with the golden catalog, so a query that is missing there is one the page was never tested with.</summary>
    [Fact]
    public void The_golden_catalog_has_every_query_as_it_is()
    {
        string catalog = JsonSerializer.Serialize(QueryCatalog.Create(), AnalysisJsonContext.Default.QueryCatalog);

        SchemaSnapshot.AssertMatches(catalog.ReplaceLineEndings("\n") + "\n", $"tests/golden/{AnalysisReport.CurrentSchemaVersion}/query-catalog.json");
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void A_query_says_what_it_is_and_can_be_asked_once_what_it_requires_is_given(string name)
    {
        ReadyQuery ready = ReadyQueries.Get(name);

        HeapQuery query = ready.With(Values(ready, static p => p.Required));

        Assert.EndsWith(".", ready.Description, StringComparison.Ordinal);
        Assert.Equal(name, query.Name);
        Assert.All(ready.Parameters, static p => Assert.EndsWith(".", p.Description, StringComparison.Ordinal));
        Assert.All(ready.Parameters, static p => Assert.NotEqual(p.Required, p.Default is not null));
        HeapQuery.Validate(query);
        Assert.Equal(query.ToJson(), HeapQuery.Parse(query.ToJson()).ToJson());
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void The_defaults_a_query_states_are_those_it_has(string name)
    {
        ReadyQuery ready = ReadyQueries.Get(name);
        Dictionary<string, QueryLiteral> required = Values(ready, static p => p.Required);

        HeapQuery stated = ready.With(required);

        // The query as its file has it, with only what is required filled in.
        ReadyQuery bare = ready with { Parameters = [.. ready.Parameters.Where(static p => p.Required)] };
        Assert.Equal(bare.With(required).ToJson(), stated.ToJson());
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Every_parameter_changes_the_query(string name)
    {
        ReadyQuery ready = ReadyQueries.Get(name);
        Dictionary<string, QueryLiteral> values = Values(ready, static _ => true);
        string before = ready.With(Values(ready, static p => p.Required)).ToJson();

        Assert.All(ready.Parameters, p =>
        {
            Dictionary<string, QueryLiteral> changed = Values(ready, static p => p.Required);
            changed[p.Name] = p.Required ? QueryLiteral.Of("Other") : values[p.Name];
            Assert.NotEqual(before, ready.With(changed).ToJson());
        });
    }

    /// <summary>A title that no field of the query has would never be seen, and a query may count by a field it does not show.</summary>
    [Theory]
    [MemberData(nameof(Names))]
    public void A_title_is_of_a_field_the_query_shows_or_may_count_by(string name)
    {
        ReadyQuery ready = ReadyQueries.Get(name);
        string[] shown = [.. ready.Query.Show ?? [], .. ready.Query.GroupBy ?? []];

        Assert.Equal(ready.FieldTitles.Count, ready.FieldTitles.Select(static t => t.Field).Distinct(StringComparer.Ordinal).Count());
        Assert.All(ready.FieldTitles, t => Assert.True(shown.Contains(t.Field) || ready.Parameters.Any(static p => p.Targets.Contains("groupBy[0]")), t.Field));
    }

    [Fact]
    public void The_objects_of_a_group_show_what_they_have_in_common_and_the_fields_with_a_title()
    {
        const string Request = "_features.Collection.";
        ReadyQuery byEndpoint = ReadyQueries.Get("web-requests-by-endpoint");
        ReadyQuery byField = ReadyQueries.Get("group-by-field");
        var group = new HeapQueryGroup([Key(QueryValueKind.Text)], new HeapQueryTotal(2, 272, null, null), "0x10");

        HeapQuery byPath = byEndpoint.ObjectsOf(byEndpoint.With([$"by={Request}Path"]), group)!;
        HeapQuery byConnection = byEndpoint.ObjectsOf(byEndpoint.With([$"by={Request}ConnectionIdFeature"]), group)!;

        Assert.Equal([$"{Request}Path", $"{Request}_endpoint.DisplayName", $"{Request}Method", $"{Request}_connectionAborted"], byPath.Show!);
        Assert.Equal([$"{Request}ConnectionIdFeature", .. byEndpoint.FieldTitles.Select(static t => t.Field)], byConnection.Show!);
        Assert.Equal(["TenantId"], byField.ObjectsOf(byField.With(["type=Shop.Order", "field=TenantId"]), group)!.Show!);
        Assert.Null(byEndpoint.ObjectsOf(byEndpoint.With([]), group with { Keys = [Key(QueryValueKind.Unreadable)] }));

        static HeapQueryValue Key(QueryValueKind kind) => new() { Kind = kind };
    }

    /// <summary>A query that asks about types that every program has, or that DumpMiner knows by name, needs no list to choose from.</summary>
    [Fact]
    public void The_queries_that_answer_without_anything_filled_in()
    {
        Assert.Equal(
            ["biggest-collections", "nearly-empty-collections", "disposed-objects", "event-subscribers", "web-requests", "web-requests-by-endpoint"],
            ReadyQueries.All.Where(static q => q.Parameters.All(static p => !p.Required)).Select(static q => q.Name));
    }

    [Fact]
    public void A_name_that_is_no_parameter_a_missing_one_and_a_wrong_value_are_refused()
    {
        ReadyQuery group = ReadyQueries.Get("group-by-field");
        ReadyQuery big = ReadyQueries.Get("biggest-collections");
        ReadyQuery empty = ReadyQueries.Get("nearly-empty-collections");
        ReadyQuery byField = ReadyQueries.Get("objects-by-field");

        Assert.Equal("group-by-field has no parameter tenant. It has type, field, minCount, derived.", Refused(group, ("tenant", QueryLiteral.Of("a"))));
        Assert.StartsWith("group-by-field needs field. field: ", Refused(group, ("type", QueryLiteral.Of("Shop.Order"))), StringComparison.Ordinal);
        Assert.Equal("items of biggest-collections must be a whole number of 1 or more, not 0.", Refused(big, ("items", QueryLiteral.Of(0))));
        Assert.Equal("items of biggest-collections must be a whole number of 1 or more, not \"many\".", Refused(big, ("items", QueryLiteral.Of("many"))));
        Assert.Equal("fillPercent of nearly-empty-collections must be a whole number from 0 to 100, not 101.", Refused(empty, ("fillPercent", QueryLiteral.Of(101))));
        Assert.Equal(
            "derived of group-by-field must be true or false, not \"yes\".",
            Refused(group, ("type", QueryLiteral.Of("Shop.Order")), ("field", QueryLiteral.Of("Id")), ("derived", QueryLiteral.Of("yes"))));
        Assert.Contains(
            "op is \"like\"",
            Refused(byField, ("type", QueryLiteral.Of("Shop.Order")), ("field", QueryLiteral.Of("Id")), ("op", QueryLiteral.Of("like")), ("value", QueryLiteral.Of(1))),
            StringComparison.Ordinal);
        Assert.Contains("There are objects-by-field, group-by-field,", Assert.Throws<ArgumentException>(static () => ReadyQueries.Get("orders")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_setting_is_a_name_and_whatever_follows_its_first_equals_sign()
    {
        HeapQuery query = ReadyQueries.Get("text-in-strings").With(["text=a=b", "ignoreCase=false"]);

        HeapQueryCondition condition = Assert.Single(query.Where!);
        Assert.Equal(("a=b", false), (condition.Value.Text, condition.IgnoreCase));
        Assert.All(["items", "=5", ""], static setting =>
            Assert.Contains("items=5000", Assert.Throws<ArgumentException>(() => ReadyQueries.Get("biggest-collections").With([setting])).Message, StringComparison.Ordinal));
        Assert.Contains("copies", Assert.Throws<ArgumentException>(() => ReadyQueries.Get("repeated-keys").With(["copy=3"])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void What_a_person_types_is_text_where_a_parameter_takes_text_and_a_value_where_it_takes_one()
    {
        Assert.Equal(QueryLiteral.Of("42"), ReadyQueries.Get("text-in-strings").Read("text", "42"));
        Assert.Equal(QueryLiteral.Of(42), ReadyQueries.Get("objects-by-field").Read("value", "42"));
        Assert.Equal(QueryLiteral.Of("true"), ReadyQueries.Get("objects-by-field").Read("field", "true"));
        Assert.Equal(QueryLiteral.Of(true), ReadyQueries.Get("objects-by-field").Read("derived", "true"));
    }

    [Fact]
    public void The_catalog_describes_every_operator_and_computed_value()
    {
        QueryCatalog catalog = QueryCatalog.Create();

        Assert.Equal(Enum.GetValues<QueryOperator>().Where(static o => o != QueryOperator.Unknown).Order(), catalog.Operators.Select(static o => o.Operator).Order());
        Assert.All(catalog.Operators, static o => Assert.NotEmpty(o.Kinds));
        Assert.Equal(Enum.GetValues<ComputedValue>().Select(ValuePath.NameOf), catalog.ComputedValues.Select(static c => c.Name));
    }

    [Fact]
    public void What_people_read_has_a_short_title_that_tells_it_from_the_others()
    {
        QueryCatalog catalog = QueryCatalog.Create();

        Assert.All(catalog.Queries, static query => AssertTitles([query.Title, .. query.Parameters.Select(static p => p.Title)]));
        Assert.All(catalog.Queries, static query => AssertTitles([.. query.FieldTitles.Select(static t => t.Title)]));
        AssertTitles([.. catalog.ComputedValues.Select(static c => c.Title)]);
    }

    private static void AssertTitles(IReadOnlyList<string> titles)
    {
        Assert.All(titles, static title => Assert.Matches("^[A-Z][^.]{2,59}$", title));
        Assert.Equal(titles.Count, titles.Distinct(StringComparer.Ordinal).Count());
    }

    private static string Refused(ReadyQuery query, params (string Name, QueryLiteral Value)[] values) =>
        Assert.Throws<ArgumentException>(() => query.With(values.ToDictionary(static v => v.Name, static v => v.Value, StringComparer.Ordinal))).Message;

    // A value of each kind that is not the default.
    private static Dictionary<string, QueryLiteral> Values(ReadyQuery ready, Func<QueryParameter, bool> which) => ready.Parameters.Where(which).ToDictionary(
        static p => p.Name,
        static p => p.Kind switch
        {
            QueryParameterKind.Integer => QueryLiteral.Of(long.Parse(p.Default!.Value.Text, System.Globalization.CultureInfo.InvariantCulture) + 1),
            QueryParameterKind.Boolean => QueryLiteral.Of(p.Default!.Value.Kind != JsonValueKind.True),
            QueryParameterKind.Operator => QueryLiteral.Of("ne"),
            QueryParameterKind.Field => QueryLiteral.Of("Status"),
            _ => QueryLiteral.Of("Some"),
        },
        StringComparer.Ordinal);
}
