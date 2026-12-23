// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// A question about the objects of a dump's heap, as data: which objects, which values they must have, and how to group
/// and order them. It is the format <c>dumpminer query --file</c> reads and the ready-made queries are written in. It
/// holds no code, and it claims nothing: it lists what matches.
/// </summary>
public sealed record HeapQuery
{
    /// <summary>Most entries of <see cref="GroupBy"/>.</summary>
    public const int MaxGroupBy = 4;

    /// <summary>Most entries of <see cref="Where"/>.</summary>
    public const int MaxConditions = 16;

    /// <summary>Most entries of <see cref="Show"/>.</summary>
    public const int MaxShown = 32;

    private const int MaxTextLength = 1024;

    // A file is for people to read, in any language.
    private static readonly JsonSerializerOptions s_file = new(AnalysisJsonContext.Default.Options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A short name for the query, such as <c>open-orders-by-tenant</c>; the answer repeats it.</summary>
    public string? Name { get; init; }

    /// <summary>What the query asks, for people.</summary>
    public string? Description { get; init; }

    /// <summary>Which objects to look at; null for the live objects of every type.</summary>
    public HeapQuerySource? From { get; init; }

    /// <summary>What an object must match, all of it, at most 16 conditions; null or empty for every object of <see cref="From"/>.</summary>
    public IReadOnlyList<HeapQueryCondition>? Where { get; init; }

    /// <summary>
    /// Values to group the matching objects by, at most four: the answer then counts the objects of
    /// each combination of values instead of listing objects. Null or empty lists objects.
    /// </summary>
    public IReadOnlyList<string>? GroupBy { get; init; }

    /// <summary>Fewest objects of a group for it to be listed; null for 1. Only with <see cref="GroupBy"/>.</summary>
    public long? MinCount { get; init; }

    /// <summary>A number to add up over the matching objects, and over each group; null for none.</summary>
    public string? Sum { get; init; }

    /// <summary>
    /// What to order by. Objects: a value of the object, <c>size()</c> when null. Groups: <c>count</c> (when null),
    /// <c>bytes</c>, or <c>sum</c> with <see cref="Sum"/>.
    /// </summary>
    public string? OrderBy { get; init; }

    /// <summary>Whether the largest come first, as they do when null.</summary>
    public bool? Descending { get; init; }

    /// <summary>Values to give with each object listed, at most 32; not with <see cref="GroupBy"/>.</summary>
    public IReadOnlyList<string>? Show { get; init; }

    /// <summary>
    /// Whether to say what holds the matching objects: the fields and roots that reference them, directly or through
    /// collections. Only live objects have holders.
    /// </summary>
    public bool Holders { get; init; }

    /// <summary>Whether the query groups objects instead of listing them.</summary>
    [JsonIgnore]
    public bool IsGrouped => GroupBy is { Count: > 0 };

    /// <summary>
    /// Reads a query from JSON. A property this version does not know is an error and not skipped: a query written for a
    /// later version would otherwise get an answer to another question. Only <c>$schema</c> is skipped, which tells an
    /// editor what to offer.
    /// </summary>
    /// <exception cref="ArgumentException">The text is not a query, or not one this version can answer; the message says why.</exception>
    public static HeapQuery Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        HeapQuery query;
        try
        {
            if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) is not JsonObject properties)
            {
                throw new ArgumentException("A heap query is a JSON object, in braces.");
            }

            properties.Remove("$schema");
            ThrowIfUnknown(properties);
            query = properties.Deserialize(Strict.HeapQuery)!;
        }
        catch (JsonException ex)
        {
            // The end of the message says where, by a property this version may name or by a line.
            throw new ArgumentException($"This is not a heap query: {ex.Message}", ex);
        }

        Validate(query);
        return query;
    }

    // What the types reject too, but in words that name what a query can have instead.
    private static void ThrowIfUnknown(JsonObject query)
    {
        ThrowIfUnknown(query, "a query", Strict.HeapQuery);
        if (query["from"] is JsonObject from)
        {
            ThrowIfUnknown(from, "from", Strict.HeapQuerySource);
            ThrowIfNone<Liveness>(from["liveness"], "from.liveness");
            ThrowIfNone<ObjectGeneration>(from["generation"], "from.generation");
        }

        foreach (JsonObject condition in (query["where"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            ThrowIfUnknown(condition, "a condition of where", Strict.HeapQueryCondition);
            ThrowIfNone<QueryOperator>(condition["op"], "op");
        }
    }

    private static void ThrowIfUnknown(JsonObject properties, string what, JsonTypeInfo type)
    {
        string[] known = [.. type.Properties.Where(static p => p.Set is not null).Select(static p => p.Name)];
        if (properties.Select(static p => p.Key).FirstOrDefault(name => !known.Contains(name)) is { } unknown)
        {
            throw new ArgumentException($"This version of DumpMiner knows no \"{unknown}\" in {what}. It knows {string.Join(", ", known)}. A query written for a later version needs that version.");
        }

        if (type.Properties.FirstOrDefault(p => p.IsRequired && !properties.ContainsKey(p.Name)) is { } missing)
        {
            throw new ArgumentException($"\"{missing.Name}\" is missing in {what}, which needs {string.Join(", ", type.Properties.Where(static p => p.IsRequired).Select(static p => p.Name))}.");
        }
    }

    private static void ThrowIfNone<T>(JsonNode? value, string property)
        where T : struct, Enum
    {
        const string Unknown = "unknown";
        string[] known = [.. Enum.GetValues<T>().Select(AnalysisJsonContext.Wire).Where(static name => name != Unknown)];
        if (value?.GetValueKind() == JsonValueKind.String && value.GetValue<string>() is var name && !known.Contains(name))
        {
            throw new ArgumentException($"{property} is \"{name}\", which this version of DumpMiner does not know. It knows {string.Join(", ", known)}.");
        }
    }

    /// <summary>
    /// The query for the objects that <paramref name="group"/> of this query's answer counts; null when no condition can
    /// name them, as for a value that could not be read.
    /// </summary>
    public HeapQuery? ObjectsOf(HeapQueryGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        List<HeapQueryCondition> where = [.. Where ?? []];
        foreach ((string field, HeapQueryValue key) in (GroupBy ?? []).Zip(group.Keys))
        {
            if (key.Kind is QueryValueKind.Absent or QueryValueKind.Unreadable or QueryValueKind.Struct or QueryValueKind.Unknown)
            {
                return null;
            }

            where.Add(key.Kind == QueryValueKind.Null
                ? new HeapQueryCondition { Field = field, Op = QueryOperator.Eq, Value = QueryLiteral.Null }
                : new HeapQueryCondition { Field = field, Op = QueryOperator.SameAs, Value = QueryLiteral.Of(group.Example) });
        }

        return where.Count > MaxConditions ? null : new HeapQuery { From = From, Where = where, Sum = Sum, Show = GroupBy, Holders = Holders };
    }

    /// <summary>The query as JSON, as <see cref="Parse"/> reads it.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Strict.HeapQuery);

    /// <summary>The query as a file to keep and edit: <see cref="ToJson"/> with the schema an editor checks it by.</summary>
    public string ToFile()
    {
        JsonObject file = JsonNode.Parse(ToJson())!.AsObject();
        file.Insert(0, "$schema", PublishedSchema.HeapQuery.Id.ToString());
        return file.ToJsonString(s_file);
    }

    /// <summary>Checks what does not depend on a dump: which parts go together, and how values are named.</summary>
    /// <exception cref="ArgumentException">The query asks for what no dump can answer.</exception>
    public static void Validate(HeapQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.From is { Type: { } type } && string.IsNullOrWhiteSpace(type))
        {
            throw new ArgumentException("from.type is empty: name a type, or leave it out for the objects of every type.");
        }

        if (query.From is { Type: null, Derived: true })
        {
            throw new ArgumentException("from.derived needs from.type: without a type, the objects of every type are looked at.");
        }

        if (query.From is { } from && (!Enum.IsDefined(from.Liveness) || from.Generation is ObjectGeneration.Unknown))
        {
            throw new ArgumentException("from.liveness or from.generation is not one this version knows.");
        }

        ThrowIfMore(query.Where?.Count, MaxConditions, "where", "conditions");
        ThrowIfMore(query.GroupBy?.Count, MaxGroupBy, "groupBy", "values");
        ThrowIfMore(query.Show?.Count, MaxShown, "show", "values");
        foreach (HeapQueryCondition condition in query.Where ?? [])
        {
            HeapQueryCondition.Validate(condition);
        }

        foreach (string value in (query.GroupBy ?? []).Concat(query.Show ?? []))
        {
            _ = ValuePath.Parse(value);
        }

        if (query.Sum is { } sum)
        {
            _ = ValuePath.Parse(sum);
        }

        if (query.IsGrouped)
        {
            ValidateGrouped(query);
        }
        else
        {
            if (query.MinCount is not null)
            {
                throw new ArgumentException("minCount needs groupBy: it is the fewest objects of a group.");
            }

            if (query.OrderBy is { } orderBy)
            {
                _ = ValuePath.Parse(orderBy);
            }
        }

        if (query.From is null or { Type: null } && query.Where is null or { Count: 0 } && !query.IsGrouped)
        {
            throw new ArgumentException("The query names no type and no condition: every object of every type is the whole heap.");
        }

        if (query.Holders && query.From is { Liveness: not Liveness.Live })
        {
            throw new ArgumentException("holders needs live objects: nothing that is alive holds a dead one.");
        }
    }

    private static void ValidateGrouped(HeapQuery query)
    {
        if (query.Show is { Count: > 0 })
        {
            throw new ArgumentException("show does not go with groupBy: a group is shown by the values it is grouped by.");
        }

        if (query.MinCount is < 1)
        {
            throw new ArgumentException("minCount must be 1 or more.");
        }

        if (query.OrderBy is not (null or HeapQueryOrder.Count or HeapQueryOrder.Bytes or HeapQueryOrder.Sum))
        {
            throw new ArgumentException($"orderBy of a query with groupBy must be {HeapQueryOrder.Count}, {HeapQueryOrder.Bytes} or {HeapQueryOrder.Sum}, not {query.OrderBy}.");
        }

        if (query.OrderBy == HeapQueryOrder.Sum && query.Sum is null)
        {
            throw new ArgumentException("orderBy sum needs sum: the number to add up.");
        }
    }

    private static void ThrowIfMore(int? count, int max, string property, string what)
    {
        if (count > max)
        {
            throw new ArgumentException($"{property} lists {count} {what}; at most {max} can be asked for at once.");
        }
    }

    internal static void ThrowIfTooLong(string text, string property)
    {
        if (text.Length > MaxTextLength)
        {
            throw new ArgumentException($"{property} is {text.Length} characters long; at most {MaxTextLength} can be compared.");
        }
    }

    // As the published documents are written, but an unknown property fails.
    internal static AnalysisJsonContext Strict { get; } = new(new JsonSerializerOptions(AnalysisJsonContext.Default.Options)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    });
}

/// <summary>What the groups of a query can be ordered by.</summary>
public static class HeapQueryOrder
{
    /// <summary>By the number of objects.</summary>
    public const string Count = "count";

    /// <summary>By the bytes the objects take, each counted by its own size.</summary>
    public const string Bytes = "bytes";

    /// <summary>By the total of the query's <see cref="HeapQuery.Sum"/>.</summary>
    public const string Sum = "sum";
}

/// <summary>Which objects a <see cref="HeapQuery"/> looks at.</summary>
public sealed record HeapQuerySource
{
    /// <summary>The full name of a type, as the type report names it; null for the objects of every type.</summary>
    public string? Type { get; init; }

    /// <summary>Whether to look at the objects of the types that derive from <see cref="Type"/> or implement it too.</summary>
    public bool Derived { get; init; }

    /// <summary>Which objects by whether a root reaches them: the live ones by default.</summary>
    public Liveness Liveness { get; init; }

    /// <summary>The part of the heap to look at; null for the whole heap.</summary>
    public ObjectGeneration? Generation { get; init; }
}

/// <summary>One thing an object must match: a value of it, compared with a constant.</summary>
public sealed record HeapQueryCondition
{
    /// <summary>
    /// The value to compare: a field, a field of a struct it holds or of an object it references as <c>Customer.Name</c>,
    /// or a computed value such as <c>count()</c>. An object whose type has no such field does not match.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public required string Field { get; init; }

    /// <summary>How to compare it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public required QueryOperator Op { get; init; }

    /// <summary>
    /// What to compare it with: a number, text, true, false or null. An enum's value is the name of a member or a number;
    /// a time, a duration or a GUID is text, as <c>2026-03-01T10:00:00Z</c> or <c>00:30:00</c>. For
    /// <see cref="QueryOperator.SameAs"/>, the address of another object.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public required QueryLiteral Value { get; init; }

    /// <summary>Whether text is compared without regard to upper and lower case.</summary>
    public bool IgnoreCase { get; init; }

    private static readonly Dictionary<string, QueryOperator> s_operators = new(StringComparer.OrdinalIgnoreCase)
    {
        ["="] = QueryOperator.Eq,
        ["=="] = QueryOperator.Eq,
        ["!="] = QueryOperator.Ne,
        ["<"] = QueryOperator.Lt,
        ["<="] = QueryOperator.Le,
        [">"] = QueryOperator.Gt,
        [">="] = QueryOperator.Ge,
    };

    /// <summary>
    /// Reads a condition a person types: a value, an operator (its name or <c>=</c>, <c>!=</c>, <c>&lt;</c>, <c>&lt;=</c>,
    /// <c>&gt;</c>, <c>&gt;=</c>) and a constant, with spaces between them, as <c>Status = Paid</c> or
    /// <c>Customer.Name contains "van der"</c>. What JSON reads as a constant is that constant, so <c>5</c> is a number and
    /// <c>"5"</c> is text; anything else is text without quotes.
    /// </summary>
    /// <exception cref="ArgumentException">The text is not a condition; the message says what one looks like.</exception>
    public static HeapQueryCondition Read(string text, bool ignoreCase = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] parts = text.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 3)
        {
            throw new ArgumentException($"\"{text}\" is not a condition: write a field, an operator and a value with spaces between them, such as Status = Paid or count() >= 1000. Compare with an empty text as TenantId = \"\".");
        }

        if (!s_operators.TryGetValue(parts[1], out QueryOperator op) && (!Enum.TryParse(parts[1].Replace("-", string.Empty, StringComparison.Ordinal), ignoreCase: true, out op) || op == QueryOperator.Unknown || char.IsAsciiDigit(parts[1][0])))
        {
            throw new ArgumentException($"\"{text}\" has no operator {parts[1]}. The operators are =, !=, <, <=, >, >= and {string.Join(", ", QueryOperatorInfo.All.Select(static o => AnalysisJsonContext.Wire(o.Operator)))}.");
        }

        QueryLiteral value = QueryLiteral.Read(parts[2]);
        if (op is QueryOperator.Contains or QueryOperator.StartsWith or QueryOperator.EndsWith && value.Kind != JsonValueKind.String)
        {
            // These look for text, so 42 is its two digits.
            value = QueryLiteral.Of(parts[2]);
        }

        var condition = new HeapQueryCondition { Field = parts[0], Op = op, Value = value };
        condition = condition with { IgnoreCase = ignoreCase && condition.Value.Kind == JsonValueKind.String && op != QueryOperator.SameAs };
        Validate(condition);
        return condition;
    }

    /// <summary>
    /// The condition as <see cref="Read"/> reads it: <c>Status = "Paid"</c>. <see cref="IgnoreCase"/> is not in it, as it
    /// is not in what a person types.
    /// </summary>
    public string Write() => $"{Field} {s_operators.FirstOrDefault(o => o.Value == Op).Key ?? AnalysisJsonContext.Wire(Op)} {Value}";

    internal static void Validate(HeapQueryCondition condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ValuePath path = ValuePath.Parse(condition.Field);
        if (!Enum.IsDefined(condition.Op) || condition.Op == QueryOperator.Unknown)
        {
            throw new ArgumentException($"The condition on {path} has an operator this version does not know.");
        }

        if (condition.Value.Kind == JsonValueKind.Null && condition.Op is not (QueryOperator.Eq or QueryOperator.Ne))
        {
            throw new ArgumentException($"{path} {AnalysisJsonContext.Wire(condition.Op)} null has no answer: compare with null by eq or ne.");
        }

        bool text = condition.Op is QueryOperator.Contains or QueryOperator.StartsWith or QueryOperator.EndsWith;
        if (text && (condition.Value.Kind != JsonValueKind.String || condition.Value.Text.Length == 0))
        {
            throw new ArgumentException($"{path} {AnalysisJsonContext.Wire(condition.Op)} needs text to look for, in quotes and not empty.");
        }

        if (condition.Value.Kind is JsonValueKind.True or JsonValueKind.False && condition.Op is not (QueryOperator.Eq or QueryOperator.Ne))
        {
            throw new ArgumentException($"{path} {AnalysisJsonContext.Wire(condition.Op)} {condition.Value} has no answer: compare with true or false by eq or ne.");
        }

        if (condition.IgnoreCase && condition.Value.Kind != JsonValueKind.String)
        {
            throw new ArgumentException($"ignoreCase on {path} needs text to compare with.");
        }

        if (condition.Op == QueryOperator.SameAs && (condition.Value.Kind != JsonValueKind.String || !ObjectReport.TryParseAddress(condition.Value.Text, out _)))
        {
            throw new ArgumentException($"{path} same-as needs {ObjectReport.AddressFormat}, of the object whose {path} to compare with.");
        }

        HeapQuery.ThrowIfTooLong(condition.Value.Text, $"The value {path} is compared with");
    }
}

/// <summary>How a <see cref="HeapQueryCondition"/> compares an object's value with its own.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<QueryOperator>))]
public enum QueryOperator
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Equal: text by its characters, a boxed value by the value in it, a time by its ticks.</summary>
    Eq,

    /// <summary>Not equal. A null is not equal to anything but null.</summary>
    Ne,

    /// <summary>Less than; false for a null, as every comparison but <see cref="Eq"/> and <see cref="Ne"/>.</summary>
    Lt,

    /// <summary>At most.</summary>
    Le,

    /// <summary>Greater than.</summary>
    Gt,

    /// <summary>At least.</summary>
    Ge,

    /// <summary>Text that has the other text in it.</summary>
    Contains,

    /// <summary>Text that starts with the other text.</summary>
    StartsWith,

    /// <summary>Text that ends with the other text.</summary>
    EndsWith,

    /// <summary>The same value as another object of the dump has there, given by that object's address.</summary>
    SameAs,
}

/// <summary>A constant of a <see cref="HeapQueryCondition"/>: a JSON number, string, true, false or null.</summary>
[JsonConverter(typeof(QueryLiteralConverter))]
public readonly record struct QueryLiteral
{
    private readonly string? _text;

    private QueryLiteral(JsonValueKind kind, string text)
    {
        Kind = kind;
        _text = text;
    }

    /// <summary>Which of the five it is.</summary>
    public JsonValueKind Kind { get; } = JsonValueKind.Null;

    /// <summary>The characters of the text, or the number as it was written; empty for true, false and null.</summary>
    public string Text => _text ?? string.Empty;

    /// <summary>No value.</summary>
    public static QueryLiteral Null { get; } = new(JsonValueKind.Null, string.Empty);

    /// <summary>A text.</summary>
    public static QueryLiteral Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new QueryLiteral(JsonValueKind.String, text);
    }

    /// <summary>A whole number.</summary>
    public static QueryLiteral Of(long number) => new(JsonValueKind.Number, number.ToString(CultureInfo.InvariantCulture));

    /// <summary>True or false.</summary>
    public static QueryLiteral Of(bool value) => new(value ? JsonValueKind.True : JsonValueKind.False, string.Empty);

    /// <summary>The JSON literal <paramref name="text"/> writes; as text when it writes none, so that a command line needs no quotes.</summary>
    public static QueryLiteral Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(text));
            if (reader.Read() && reader.TokenType is not (JsonTokenType.StartObject or JsonTokenType.StartArray) && QueryLiteralConverter.Of(ref reader) is { } literal && !reader.Read())
            {
                return literal;
            }
        }
        catch (JsonException)
        {
        }

        return Of(text);
    }

    /// <summary>The literal as JSON writes it.</summary>
    public override string ToString() => Kind switch
    {
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => Text,
        JsonValueKind.String => $"\"{JsonEncodedText.Encode(Text, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\"",
        _ => "null",
    };

    internal static QueryLiteral Number(string text) => new(JsonValueKind.Number, text);
}

/// <summary>Reads and writes a <see cref="QueryLiteral"/> as the JSON value it is.</summary>
public sealed class QueryLiteralConverter : JsonConverter<QueryLiteral>
{
    /// <inheritdoc/>
    public override bool HandleNull => true;

    /// <inheritdoc/>
    public override QueryLiteral Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        Of(ref reader) ?? throw new JsonException("The value to compare with must be a number, text, true, false or null.");

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, QueryLiteral value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        switch (value.Kind)
        {
            case JsonValueKind.True or JsonValueKind.False:
                writer.WriteBooleanValue(value.Kind == JsonValueKind.True);
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(value.Text);
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(value.Text);
                break;
            default:
                writer.WriteNullValue();
                break;
        }
    }

    internal static QueryLiteral? Of(ref Utf8JsonReader reader) => reader.TokenType switch
    {
        JsonTokenType.Null => QueryLiteral.Null,
        JsonTokenType.True => QueryLiteral.Of(true),
        JsonTokenType.False => QueryLiteral.Of(false),
        JsonTokenType.String => QueryLiteral.Of(reader.GetString()!),
        // As written: a number of many digits stays exact.
        JsonTokenType.Number => QueryLiteral.Number(System.Text.Encoding.UTF8.GetString(reader.HasValueSequence ? System.Buffers.BuffersExtensions.ToArray(reader.ValueSequence) : reader.ValueSpan)),
        _ => null,
    };
}
