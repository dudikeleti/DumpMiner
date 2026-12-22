// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus;

/// <summary>
/// The value of a field of type <c>object</c>: a query says the type of a boxed value with it, since 7 as an
/// <c>int</c> and as a <c>long</c> are different keys.
/// </summary>
internal readonly record struct Boxed(object? Value);

/// <summary>
/// Heap queries with their right answers, for a scenario's facts: each query is written as <c>dumpminer query</c> takes
/// it, and its answer is worked out by the living program from its own objects, not from a dump.
/// </summary>
internal sealed class HeapQuestions
{
    private readonly JsonArray _questions = [];

    /// <summary>The queries and their answers, as the scenario's facts hold them under <c>queries</c>.</summary>
    public JsonArray ToJson() => _questions;

    /// <summary>A query that lists objects: <paramref name="shown"/> gives the values the query's <c>show</c> asks for.</summary>
    /// <param name="name">Names the question in test output.</param>
    /// <param name="query">The query.</param>
    /// <param name="matches">The objects the query must find, all of them.</param>
    /// <param name="shown">What the query shows of an object, in the order of its <c>show</c>.</param>
    /// <param name="ordered">Whether <paramref name="matches"/> are in the order the query must list them; otherwise any order is right.</param>
    /// <param name="holders">How many of the objects each field or root holds, directly or through collections; null when the query does not ask.</param>
    /// <param name="among">
    /// Set when the runtime may keep objects of its own that match too: only the objects a field whose name starts with
    /// this holds are the answer.
    /// </param>
    public void List<T>(
        string name, JsonObject query, IEnumerable<T> matches, Func<T, object?[]> shown, bool ordered = false, IReadOnlyDictionary<string, int>? holders = null, string? among = null)
    {
        JsonNode[] rows = [.. matches.Select(m => (JsonNode)new JsonArray([.. shown(m).Select(Value)]))];
        var answer = new JsonObject { ["count"] = rows.Length, ["ordered"] = ordered, ["shown"] = new JsonArray([.. rows]) };
        if (holders is not null)
        {
            answer["holders"] = new JsonObject([.. holders.Select(static h => new KeyValuePair<string, JsonNode?>(h.Key, h.Value))]);
        }

        if (among is not null)
        {
            answer["among"] = among;
        }

        Add(name, query, answer);
    }

    /// <summary>A query that groups objects by value.</summary>
    /// <param name="name">Names the question in test output.</param>
    /// <param name="query">The query.</param>
    /// <param name="matches">The objects the query must find, all of them.</param>
    /// <param name="keys">The values the query groups an object by, in the order of its <c>groupBy</c>.</param>
    /// <param name="sum">The value the query sums, when it sums one.</param>
    /// <param name="minCount">Fewest objects of a group the query lists.</param>
    public void Groups<T>(string name, JsonObject query, IEnumerable<T> matches, Func<T, object?[]> keys, Func<T, double>? sum = null, int minCount = 1)
    {
        T[] all = [.. matches];
        JsonNode[] groups =
        [
            .. all.GroupBy(m => new JsonArray([.. keys(m).Select(Value)]).ToJsonString(), StringComparer.Ordinal)
                .Where(g => g.Count() >= minCount)
                .Select(g =>
                {
                    var group = new JsonObject { ["keys"] = JsonNode.Parse(g.Key), ["count"] = g.Count() };
                    if (sum is not null)
                    {
                        group["sum"] = g.Sum(sum);
                    }

                    return (JsonNode)group;
                }),
        ];
        Add(name, query, new JsonObject { ["count"] = all.Length, ["groups"] = new JsonArray([.. groups]) });
    }

    /// <summary>A query that comes with DumpMiner, with values for its parameters; it stands where a query does.</summary>
    /// <param name="name">Its name, as <c>dumpminer queries</c> lists it.</param>
    /// <param name="set">The parameters to give, by name.</param>
    public static JsonObject Ready(string name, params (string Parameter, JsonNode? Value)[] set) =>
        new() { ["ready"] = name, ["set"] = new JsonObject(set.Select(static s => new KeyValuePair<string, JsonNode?>(s.Parameter, s.Value))) };

    /// <summary>A condition of a query.</summary>
    public static JsonObject Where(string field, string op, JsonNode? value, bool ignoreCase = false)
    {
        var condition = new JsonObject { ["field"] = field, ["op"] = op, ["value"] = value };
        if (ignoreCase)
        {
            condition["ignoreCase"] = true;
        }

        return condition;
    }

    private void Add(string name, JsonObject query, JsonObject answer) => _questions.Add((JsonNode)new JsonObject { ["name"] = name, ["query"] = query, ["answer"] = answer });

    /// <summary>
    /// A value as a query reports it. Text is given as it is, numbers and times as invariant text, and a value that is
    /// null as kind <c>null</c> alone.
    /// </summary>
    private static JsonNode Value(object? value)
    {
        if (value is Boxed boxed)
        {
            JsonNode inner = Value(boxed.Value);
            if (boxed.Value is not (null or string))
            {
                inner["type"] = boxed.Value.GetType().FullName;
            }

            return inner;
        }

        (string kind, string? text) = value switch
        {
            null => ("null", null),
            bool b => ("boolean", b ? "true" : "false"),
            char c => ("character", c.ToString()),
            string s => ("text", s),
            Guid g => ("guid", g.ToString("D")),
            DateTime t => ("time", t.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", CultureInfo.InvariantCulture)),
            DateTimeOffset o => ("time", o.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture)),
#if !NETFRAMEWORK
            DateOnly d => ("time", d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            TimeOnly t => ("time", t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)),
#endif
            TimeSpan d => ("duration", d.ToString("c", CultureInfo.InvariantCulture)),
            decimal m => ("number", (m / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture)),
            // .NET Framework writes negative zero as 0.
            double and 0 when double.IsNegativeInfinity(1 / (double)value) => ("number", "-0"),
            double d => ("number", d.ToString("R", CultureInfo.InvariantCulture)),
            float f => ("number", f.ToString("R", CultureInfo.InvariantCulture)),
            Enum e => ("integer", Convert.ToInt64(e, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)),
            Type t => ("type", t.FullName),
            IFormattable n => ("integer", n.ToString(null, CultureInfo.InvariantCulture)),
            _ => throw new ArgumentException($"No label for a {value.GetType()}.", nameof(value)),
        };
        var label = new JsonObject { ["kind"] = kind };
        if (text is not null)
        {
            label["text"] = text;
        }

        if (value is Enum member && Enum.IsDefined(member.GetType(), member))
        {
            label["member"] = member.ToString();
        }

        return label;
    }
}
