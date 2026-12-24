// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Mcp;

/// <summary>Checks a tool's listed output schema against the published schema of its result.</summary>
internal static class ListedSchemaAssert
{
    // The listed schema is the published one without the keywords that describe it, and with the values that a oneOf
    // describes one by one in an enum, and a part that comes again as a reference to the first: it accepts the same
    // documents.
    // Its own title and description stay, and name the published file.
    public static void Equivalent(PublishedSchema schema, JsonElement listed)
    {
        using var published = JsonDocument.Parse(schema.Open());
        JsonElement root = published.RootElement;
        Assert.Equal(root.GetProperty("title").GetString(), listed.GetProperty("title").GetString());
        Assert.Contains(root.GetProperty("$id").GetString()!, listed.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.False(listed.TryGetProperty("$id", out _), schema.Name);
        AssertSameExceptDescriptions(root, listed, listed, $"{schema.Name}#", isRoot: true);
    }

    private static void AssertSameExceptDescriptions(JsonElement published, JsonElement listed, JsonElement document, string path, bool isRoot = false)
    {
        string[] descriptive = ["title", "description", "examples", "$comment", "x-dumpminer-open"];
        string[] namedSchemas = ["properties", "patternProperties", "$defs", "dependentSchemas"];
        string[] schemaLists = ["anyOf", "oneOf", "allOf", "prefixItems"];
        string[] schemas = ["items", "additionalProperties", "not", "if", "then", "else", "contains", "propertyNames", "unevaluatedItems", "unevaluatedProperties"];
        if (published.ValueKind != JsonValueKind.Object)
        {
            Assert.True(JsonElement.DeepEquals(published, listed), path);
            return;
        }

        if (listed.TryGetProperty("$ref", out JsonElement reference))
        {
            JsonElement target = At(document, reference.GetString()!);
            if (!published.TryGetProperty("$ref", out _))
            {
                Assert.Single(listed.EnumerateObject());
                Assert.False(target.TryGetProperty("$ref", out _), path);
                AssertSameExceptDescriptions(published, target, document, path);
                return;
            }
        }

        string[] kept = [.. published.EnumerateObject().Select(p => p.Name).Where(n => !descriptive.Contains(n) && !(isRoot && n == "$id"))];
        if (published.TryGetProperty("oneOf", out JsonElement options) && listed.TryGetProperty("enum", out JsonElement values))
        {
            Assert.Equal(options.EnumerateArray().Select(ValueOf), values.EnumerateArray().Select(static v => v.GetRawText()));
            kept = [.. kept.Where(static n => n != "oneOf")];
            listed = JsonElement.Parse(JsonSerializer.Serialize(listed.EnumerateObject().Where(static p => p.Name != "enum").ToDictionary(static p => p.Name, static p => p.Value)));
        }

        string[] listedNames = [.. listed.EnumerateObject().Select(p => p.Name).Where(n => !(isRoot && n is "title" or "description"))];
        Assert.Equal(kept.Order(), listedNames.Order());
        foreach (string keyword in kept)
        {
            JsonElement from = published.GetProperty(keyword);
            JsonElement to = listed.GetProperty(keyword);
            if (namedSchemas.Contains(keyword))
            {
                Assert.Equal(from.EnumerateObject().Select(p => p.Name), to.EnumerateObject().Select(p => p.Name));
                foreach (JsonProperty named in from.EnumerateObject())
                {
                    AssertSameExceptDescriptions(named.Value, to.GetProperty(named.Name), document, $"{path}/{keyword}/{named.Name}");
                }
            }
            else if (schemaLists.Contains(keyword))
            {
                Assert.Equal(from.GetArrayLength(), to.GetArrayLength());
                for (int i = 0; i < from.GetArrayLength(); i++)
                {
                    AssertSameExceptDescriptions(from[i], to[i], document, $"{path}/{keyword}/{i}");
                }
            }
            else if (schemas.Contains(keyword))
            {
                AssertSameExceptDescriptions(from, to, document, $"{path}/{keyword}");
            }
            else
            {
                Assert.True(JsonElement.DeepEquals(from, to), $"{path}/{keyword}");
            }
        }
    }

    // The part of a document that a reference names, as #/properties/page/anyOf/0.
    private static JsonElement At(JsonElement document, string reference)
    {
        Assert.StartsWith("#/", reference, StringComparison.Ordinal);
        return reference[2..].Split('/').Aggregate(document, static (at, step) => at.ValueKind == JsonValueKind.Array
            ? at[int.Parse(step, CultureInfo.InvariantCulture)]
            : at.GetProperty(step.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)));
    }

    // The one value that a schema allows, as JSON.
    private static string ValueOf(JsonElement option)
    {
        JsonProperty keyword = Assert.Single(option.EnumerateObject(), static p => p.Name is not ("title" or "description" or "examples" or "$comment"));
        if (keyword.Name == "const")
        {
            return keyword.Value.GetRawText();
        }

        Assert.Equal(("type", "null"), (keyword.Name, keyword.Value.GetString()));
        return "null";
    }
}
