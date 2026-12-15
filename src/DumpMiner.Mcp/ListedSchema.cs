// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;

namespace DumpMiner.Mcp;

/// <summary>
/// The output schema a tool is listed with: its published schema without the keywords that only describe it (each
/// field's title and description), which validate nothing and are most of its size, so that the tool list stays small.
/// What it accepts is the published schema's; its own description names the published file, which has every field's.
/// </summary>
internal static class ListedSchema
{
    // The keywords of JSON Schema 2020-12 whose value is a schema, an array of schemas, or an object of named schemas.
    private static readonly FrozenSet<string> Subschema = FrozenSet.Create(
        StringComparer.Ordinal, "items", "additionalProperties", "not", "if", "then", "else", "contains", "propertyNames", "unevaluatedItems", "unevaluatedProperties");

    private static readonly FrozenSet<string> Subschemas = FrozenSet.Create(StringComparer.Ordinal, "anyOf", "oneOf", "allOf", "prefixItems");

    private static readonly FrozenSet<string> NamedSubschemas = FrozenSet.Create(StringComparer.Ordinal, "properties", "patternProperties", "$defs", "dependentSchemas");

    /// <summary>The annotation keywords that are left out.</summary>
    internal static readonly FrozenSet<string> Descriptive = FrozenSet.Create(StringComparer.Ordinal, "title", "description", "examples", "$comment");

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
        listed.Insert(1, "title", published["title"]!.GetValue<string>());
        listed.Insert(2, "description", $"{published["description"]!.GetValue<string>()} Each field is described in {published["$id"]!.GetValue<string>()}.");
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
}
