// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// The heap queries that come with DumpMiner and what a query can be made of, as <c>dumpminer queries --json</c> writes
/// them: what a page or an agent needs to offer them as lists to choose from.
/// </summary>
public sealed record QueryCatalog
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The queries, in the order to offer them.</summary>
    public required IReadOnlyList<ReadyQuery> Queries { get; init; }

    /// <summary>The values a query can compute from an object, besides those its fields hold.</summary>
    public required IReadOnlyList<ComputedValueInfo> ComputedValues { get; init; }

    /// <summary>The operators, with the kinds of values each compares.</summary>
    public required IReadOnlyList<QueryOperatorInfo> Operators { get; init; }

    /// <summary>The catalog of this version.</summary>
    public static QueryCatalog Create() => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Queries = ReadyQueries.All,
        ComputedValues = [.. ValuePath.Computed.Select(static c => new ComputedValueInfo(c.Name, c.Title, c.Kind, c.Description))],
        Operators = QueryOperatorInfo.All,
    };
}

/// <summary>A value a query computes from an object.</summary>
/// <param name="Name">The name queries use, such as <c>count()</c>. After a field and a dot it is of the object the field references.</param>
/// <param name="Title">A few words for it, as a table's column is headed.</param>
/// <param name="Kind">What the value is; null for one that depends on the object.</param>
/// <param name="Description">What it says.</param>
public sealed record ComputedValueInfo(string Name, string Title, QueryValueKind? Kind, string Description);

/// <summary>An operator of a condition.</summary>
/// <param name="Operator">The operator.</param>
/// <param name="Description">What it asks, in words that follow the value's name.</param>
/// <param name="Kinds">The kinds of values it compares.</param>
public sealed record QueryOperatorInfo(QueryOperator Operator, string Description, IReadOnlyList<QueryValueKind> Kinds)
{
    private static readonly QueryValueKind[] s_ordered = [QueryValueKind.Integer, QueryValueKind.Number, QueryValueKind.Character, QueryValueKind.Time, QueryValueKind.Duration];
    private static readonly QueryValueKind[] s_text = [QueryValueKind.Text, QueryValueKind.Type];
    private static readonly QueryValueKind[] s_equal = [QueryValueKind.Boolean, .. s_ordered, .. s_text, QueryValueKind.Guid, QueryValueKind.Object];

    internal static IReadOnlyList<QueryOperatorInfo> All { get; } =
    [
        new(QueryOperator.Eq, "is", s_equal),
        new(QueryOperator.Ne, "is not", s_equal),
        new(QueryOperator.Lt, "is less than", s_ordered),
        new(QueryOperator.Le, "is at most", s_ordered),
        new(QueryOperator.Gt, "is more than", s_ordered),
        new(QueryOperator.Ge, "is at least", s_ordered),
        new(QueryOperator.Contains, "contains", s_text),
        new(QueryOperator.StartsWith, "starts with", s_text),
        new(QueryOperator.EndsWith, "ends with", s_text),
        new(QueryOperator.SameAs, "is the same as in the object at", s_equal),
    ];
}

/// <summary>What a parameter of a ready-made query takes, and so how to offer it.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<QueryParameterKind>))]
[SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "The kinds are named after the values they are.")]
public enum QueryParameterKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The full name of a type of the heap, as the type report lists it.</summary>
    Type,

    /// <summary>A field of that type, as the field report lists it, or a computed value.</summary>
    Field,

    /// <summary>One of the operators.</summary>
    Operator,

    /// <summary>A constant that fits the field.</summary>
    Value,

    /// <summary>Text.</summary>
    Text,

    /// <summary>A whole number.</summary>
    Integer,

    /// <summary>True or false.</summary>
    Boolean,
}

/// <summary>One thing to fill in or change in a ready-made query.</summary>
public sealed record QueryParameter
{
    /// <summary>The name to give it by.</summary>
    public required string Name { get; init; }

    /// <summary>A few words for it, as a form labels it.</summary>
    public required string Title { get; init; }

    /// <summary>What it takes.</summary>
    public required QueryParameterKind Kind { get; init; }

    /// <summary>The places of the query it goes to, as <c>where[0].value</c>.</summary>
    public required IReadOnlyList<string> Targets { get; init; }

    /// <summary>Whether the query means nothing without it.</summary>
    public required bool Required { get; init; }

    /// <summary>What it is when it is not given; null for a required one.</summary>
    public QueryLiteral? Default { get; init; }

    /// <summary>The smallest number it takes; null for no limit.</summary>
    public long? Minimum { get; init; }

    /// <summary>The largest number it takes; null for no limit.</summary>
    public long? Maximum { get; init; }

    /// <summary>What it is, for people.</summary>
    public required string Description { get; init; }
}

/// <summary>What to call a field for people, as a table's column is headed.</summary>
/// <param name="Field">The field, as the query names it.</param>
/// <param name="Title">A few words for it.</param>
public sealed record FieldTitle(string Field, string Title);

/// <summary>
/// A heap query that comes with DumpMiner: a <see cref="HeapQuery"/> with places to fill in. It answers a question and
/// claims nothing, so every number in it can be changed.
/// </summary>
public sealed record ReadyQuery
{
    /// <summary>The query's name, as <c>dumpminer query --ready</c> takes it.</summary>
    [JsonIgnore]
    public string Name => Query.Name!;

    /// <summary>A few words that say what it lists.</summary>
    public required string Title { get; init; }

    /// <summary>What it lists and when that helps.</summary>
    public required string Description { get; init; }

    /// <summary>The query with its defaults; what is required is empty in it.</summary>
    public required HeapQuery Query { get; init; }

    /// <summary>What to fill in or change, in the order to ask.</summary>
    public required IReadOnlyList<QueryParameter> Parameters { get; init; }

    /// <summary>
    /// What to call the fields of the query whose own names say little to a person, which are also those worth seeing of
    /// the objects of a group; empty when none needs it.
    /// </summary>
    public IReadOnlyList<FieldTitle> FieldTitles { get; init; } = [];

    /// <summary>
    /// The query for the objects that <paramref name="group"/> of this query's answer counts, as
    /// <see cref="HeapQuery.ObjectsOf"/> writes it, that also shows the fields this query has a title for.
    /// </summary>
    /// <param name="query">This query with its parameters, whose answer has the group.</param>
    /// <param name="group">One of the groups of that answer.</param>
    public HeapQuery? ObjectsOf(HeapQuery query, HeapQueryGroup group)
    {
        ArgumentNullException.ThrowIfNull(query);
        HeapQuery? objects = query.ObjectsOf(group);
        return objects is null || FieldTitles.Count == 0
            ? objects
            : objects with { Show = [.. (objects.Show ?? []).Union(FieldTitles.Select(static t => t.Field), StringComparer.Ordinal)] };
    }

    /// <summary>
    /// What a person typed for the parameter called <paramref name="name"/>: as it is for a parameter that takes text or
    /// a name, and as <see cref="QueryLiteral.Read"/> reads it for any other.
    /// </summary>
    public QueryLiteral Read(string name, string text) => Parameters.FirstOrDefault(p => p.Name == name)?.Kind is QueryParameterKind.Type or QueryParameterKind.Field or QueryParameterKind.Operator or QueryParameterKind.Text
        ? QueryLiteral.Of(text)
        : QueryLiteral.Read(text);

    /// <summary>The query with what a person typed for its parameters, each as <c>name=value</c>.</summary>
    /// <exception cref="ArgumentException">One is not a name and a value, or <see cref="With(IReadOnlyDictionary{string, QueryLiteral})"/> refuses them.</exception>
    public HeapQuery With(IEnumerable<string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Dictionary<string, QueryLiteral> values = new(StringComparer.Ordinal);
        foreach (string setting in settings)
        {
            int equals = setting.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw new ArgumentException($"\"{setting}\" is not a parameter's name and value, as items=5000.");
            }

            values[setting[..equals]] = Read(setting[..equals], setting[(equals + 1)..]);
        }

        return With(values);
    }

    /// <summary>The query with <paramref name="values"/> for its parameters.</summary>
    /// <param name="values">A value for each required parameter, and for any other to change, by name.</param>
    /// <exception cref="ArgumentException">A name is no parameter, a required one is missing, or a value is not what its parameter takes.</exception>
    public HeapQuery With(IReadOnlyDictionary<string, QueryLiteral> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Keys.FirstOrDefault(name => Parameters.All(p => p.Name != name)) is { } unknown)
        {
            throw new ArgumentException($"{Name} has no parameter {unknown}. It has {string.Join(", ", Parameters.Select(static p => p.Name))}.");
        }

        JsonNode query = JsonNode.Parse(Query.ToJson())!;
        QueryParameter[] missing = [.. Parameters.Where(p => p.Required && !values.ContainsKey(p.Name))];
        if (missing.Length > 0)
        {
            throw new ArgumentException($"{Name} needs {string.Join(", ", missing.Select(static p => p.Name))}. {string.Join(" ", missing.Select(static p => $"{p.Name}: {p.Description}"))}");
        }

        foreach (QueryParameter parameter in Parameters)
        {
            if (!values.TryGetValue(parameter.Name, out QueryLiteral value))
            {
                value = parameter.Default ?? QueryLiteral.Null;
            }

            Check(parameter, value);
            foreach (string target in parameter.Targets)
            {
                Set(query, target, value);
            }
        }

        return HeapQuery.Parse(query.ToJsonString());
    }

    private void Check(QueryParameter parameter, QueryLiteral value)
    {
        bool fits = parameter.Kind switch
        {
            QueryParameterKind.Value => true,
            QueryParameterKind.Boolean => value.Kind is JsonValueKind.True or JsonValueKind.False,
            QueryParameterKind.Integer => value.Kind == JsonValueKind.Number && long.TryParse(value.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number)
                && number >= (parameter.Minimum ?? long.MinValue) && number <= (parameter.Maximum ?? long.MaxValue),
            _ => value.Kind == JsonValueKind.String && value.Text.Length > 0,
        };
        if (!fits)
        {
            string wanted = parameter.Kind switch
            {
                QueryParameterKind.Boolean => "true or false",
                QueryParameterKind.Integer => (parameter.Minimum, parameter.Maximum) switch
                {
                    ({ } min, { } max) => $"a whole number from {min} to {max}",
                    ({ } min, null) => $"a whole number of {min} or more",
                    _ => "a whole number",
                },
                _ => "text that is not empty",
            };
            throw new ArgumentException($"{parameter.Name} of {Name} must be {wanted}, not {value}.");
        }
    }

    // A target is properties joined by dots, each perhaps with an index in brackets.
    private static void Set(JsonNode query, string target, QueryLiteral value)
    {
        JsonNode at = query;
        string[] steps = target.Replace("[", ".", StringComparison.Ordinal).Replace("]", string.Empty, StringComparison.Ordinal).Split('.');
        for (int i = 0; i < steps.Length; i++)
        {
            bool last = i == steps.Length - 1;
            if (at is JsonArray array)
            {
                int index = int.Parse(steps[i], CultureInfo.InvariantCulture);
                if (last)
                {
                    array[index] = Node(value);
                }

                at = last ? at : array[index]!;
            }
            else
            {
                if (last)
                {
                    at[steps[i]] = Node(value);
                }

                at = last ? at : at[steps[i]] ??= new JsonObject();
            }
        }
    }

    private static JsonNode? Node(QueryLiteral value) => JsonSerializer.SerializeToNode(value, AnalysisJsonContext.Default.QueryLiteral);
}

/// <summary>The heap queries that come with DumpMiner, from <c>queries</c> in its repository.</summary>
public static class ReadyQueries
{
    // In the order to offer them.
    private static readonly string[] s_names =
    [
        "objects-by-field",
        "group-by-field",
        "repeated-keys",
        "biggest-collections",
        "nearly-empty-collections",
        "disposed-objects",
        "text-in-strings",
        "event-subscribers",
        "web-requests",
        "web-requests-by-endpoint",
    ];

    /// <summary>The queries, in the order to offer them.</summary>
    public static IReadOnlyList<ReadyQuery> All { get; } = [.. s_names.Select(Load)];

    /// <summary>The query called <paramref name="name"/>.</summary>
    /// <exception cref="ArgumentException">There is none; the message lists them.</exception>
    public static ReadyQuery Get(string name) => All.FirstOrDefault(q => q.Name == name)
        ?? throw new ArgumentException($"There is no ready-made query {name}. There are {string.Join(", ", s_names)}.");

    private static ReadyQuery Load(string name)
    {
        using Stream file = typeof(ReadyQueries).Assembly.GetManifestResourceStream($"DumpMiner.Queries/{name}.json")
            ?? throw new InvalidOperationException($"The query {name} is not in the assembly.");
        ReadyQuery query = JsonSerializer.Deserialize(file, HeapQuery.Strict.ReadyQuery)!;
        return query.Query.Name == name ? query : throw new InvalidOperationException($"The query in {name}.json is called {query.Query.Name}.");
    }
}
