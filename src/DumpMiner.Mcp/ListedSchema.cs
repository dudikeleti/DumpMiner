// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;

namespace DumpMiner.Mcp;

/// <summary>
/// The output schema a tool is listed with: its published schema without the keywords that only describe it (each
/// field's title and description, and that an enumeration may grow), which validate nothing and are most of its size,
/// with the values of an enumeration, which are then only names, in one <c>enum</c>, and with a part that comes again as a
/// reference to the first, so that the tool list stays small. What it accepts is the published schema's; its own
/// description names the published file, which has every field's, and the tool's says what the result is.
/// </summary>
internal static class ListedSchema
{
    // The keywords of JSON Schema 2020-12 whose value is a schema, an array of schemas, or an object of named schemas.
    private static readonly FrozenSet<string> Subschema = FrozenSet.Create(
        StringComparer.Ordinal, "items", "additionalProperties", "not", "if", "then", "else", "contains", "propertyNames", "unevaluatedItems", "unevaluatedProperties");

    private static readonly FrozenSet<string> Subschemas = FrozenSet.Create(StringComparer.Ordinal, "anyOf", "oneOf", "allOf", "prefixItems");

    private static readonly FrozenSet<string> NamedSubschemas = FrozenSet.Create(StringComparer.Ordinal, "properties", "patternProperties", "$defs", "dependentSchemas");

    /// <summary>The annotation keywords that are left out.</summary>
    internal static readonly FrozenSet<string> Descriptive = FrozenSet.Create(StringComparer.Ordinal, "title", "description", "examples", "$comment", "x-dumpminer-open");

    /// <summary>The schema <paramref name="schema"/>'s tool is listed with.</summary>
    public static JsonElement Of(PublishedSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        JsonObject published;
        using (Stream stream = schema.Open())
        {
            published = JsonNode.Parse(stream)!.AsObject();
        }

        // Without the published $id: this is another document, and two tools never list one $id twice.
        var listed = (JsonObject)WithoutDescriptions(published);
        listed.Remove("$id");
        ReferToRepeated(listed, "#", []);
        listed.Insert(1, "title", published["title"]!.GetValue<string>());
        listed.Insert(2, "description", $"Each field is described in {published["$id"]!.GetValue<string>()}.");
        return JsonElement.Parse(listed.ToJsonString());
    }

    // A copy of a schema without its descriptive keywords; properties named "title" or "description" stay.
    private static JsonNode WithoutDescriptions(JsonNode schema)
    {
        if (schema is not JsonObject keywords)
        {
            return schema.DeepClone();
        }

        var copy = new JsonObject();
        foreach ((string keyword, JsonNode? value) in keywords)
        {
            if (Descriptive.Contains(keyword))
            {
                continue;
            }

            if (keyword == "oneOf" && ValuesOf(value!.AsArray()) is { } values)
            {
                copy["enum"] = values;
                continue;
            }

            copy[keyword] = value switch
            {
                JsonObject named when NamedSubschemas.Contains(keyword) => new JsonObject(named.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)WithoutDescriptions(p.Value!)))),
                JsonArray list when Subschemas.Contains(keyword) => new JsonArray([.. list.Select(item => WithoutDescriptions(item!))]),
                not null when Subschema.Contains(keyword) => WithoutDescriptions(value),
                _ => value?.DeepClone(),
            };
        }

        return copy;
    }

    // Replaces each schema that the document already had, in its order, by a reference to where. A schema that is referred
    // to stays where it is, and so does all that the references of the published schema name: were it inside a schema that
    // comes again, the first of these would have had it before.
    private static void ReferToRepeated(JsonObject schema, string pointer, Dictionary<string, string> places)
    {
        foreach ((string keyword, JsonNode? value) in schema.ToArray())
        {
            string at = $"{pointer}/{keyword}";
            switch (value)
            {
                case JsonObject named when NamedSubschemas.Contains(keyword):
                    foreach ((string name, JsonNode? part) in named.ToArray())
                    {
                        named[name] = Once(part!, $"{at}/{name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal)}");
                    }

                    break;
                case JsonArray list when Subschemas.Contains(keyword):
                    for (int i = 0; i < list.Count; i++)
                    {
                        list[i] = Once(list[i]!, string.Create(CultureInfo.InvariantCulture, $"{at}/{i}"));
                    }

                    break;
                case not null when Subschema.Contains(keyword):
                    schema[keyword] = Once(value, at);
                    break;
            }
        }

        JsonNode Once(JsonNode part, string at)
        {
            string text = part.ToJsonString();
            if (places.TryGetValue(text, out string? first))
            {
                var reference = new JsonObject { ["$ref"] = first };
                return reference.ToJsonString().Length < text.Length ? reference : part.DeepClone();
            }

            places.Add(text, at);
            if (part is JsonObject keywords)
            {
                ReferToRepeated(keywords, at, places);
            }

            return part.DeepClone();
        }
    }

    // The values that a list of schemas allows, when each allows one value; null when one allows more.
    private static JsonArray? ValuesOf(JsonArray options)
    {
        var values = new JsonArray();
        foreach (JsonObject option in options.Select(static o => o!.AsObject()))
        {
            string[] keywords = [.. option.Select(static k => k.Key).Where(static k => !Descriptive.Contains(k))];
            if (keywords is ["const"])
            {
                values.Add(option["const"]?.DeepClone());
            }
            else if (keywords is ["type"] && option["type"] is JsonValue type && type.TryGetValue(out string? name) && name == "null")
            {
                values.Add(null);
            }
            else
            {
                return null;
            }
        }

        return values;
    }
}
