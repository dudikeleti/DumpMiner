// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using DumpMiner.Analysis;
using DumpMiner.Serialization;

namespace DumpMiner.Tests;

/// <summary>
/// Builds a published JSON Schema from contract types and their XML documentation, so the types are the single
/// source of truth for the schema.
/// </summary>
internal static class JsonSchemaGenerator
{
    /// <summary>The schema of <paramref name="root"/>: with every property required, unless it has no <c>schemaVersion</c>, being a document DumpMiner reads.</summary>
    public static string Generate(JsonSerializerOptions options, Type root, string id, string title, string schemaVersion)
    {
        var docs = new XmlDocumentation();
        var exporterOptions = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, node) => Describe(context, node, docs, options),
        };

        JsonObject schema = options.GetJsonSchemaAsNode(root, exporterOptions).AsObject();
        schema.Insert(0, "$schema", "https://json-schema.org/draft/2020-12/schema");
        schema.Insert(1, "$id", id);
        schema.Insert(2, "title", title);
        if (schema["properties"]!["schemaVersion"] is { } version)
        {
            version["const"] = schemaVersion;
            RequireAllProperties(schema);
        }
        else
        {
            schema["properties"]!.AsObject().Insert(0, "$schema", new JsonObject { ["description"] = "This schema's address, for editors.", ["type"] = "string" });
        }

        // The published file uses LF on every OS; indented JSON would otherwise use the OS line ending.
        return schema.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
    }

    // Writers always emit every property, null included, so a reader may rely on each one being present.
    private static void RequireAllProperties(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject schema:
                JsonObject? properties = schema["properties"] as JsonObject;
                if (properties is not null)
                {
                    schema["required"] = new JsonArray([.. properties.Select(p => JsonValue.Create(p.Key))]);
                }

                foreach (var (name, child) in schema)
                {
                    // The values of "properties" are schemas, while the object itself is a map of names, which can
                    // include a property named "properties".
                    if (properties is not null && child == properties)
                    {
                        foreach (var (_, property) in properties)
                        {
                            RequireAllProperties(property);
                        }
                    }
                    else if (name != "required")
                    {
                        RequireAllProperties(child);
                    }
                }

                break;
            case JsonArray items:
                foreach (JsonNode? item in items)
                {
                    RequireAllProperties(item);
                }

                break;
        }
    }

    private static JsonNode Describe(JsonSchemaExporterContext context, JsonNode node, XmlDocumentation docs, JsonSerializerOptions options)
    {
        Type type = Nullable.GetUnderlyingType(context.TypeInfo.Type) ?? context.TypeInfo.Type;
        if (type == typeof(QueryLiteral))
        {
            // Its converter reads and writes any single value, which the exporter cannot see.
            node = new JsonObject { ["type"] = new JsonArray("string", "number", "boolean", "null") };
        }

        if (node is not JsonObject schema)
        {
            return node;
        }

        string? description = context.PropertyInfo?.AttributeProvider is MemberInfo member
            ? docs.Member(member)
            : docs.Type(type);
        if (description is not null)
        {
            schema.Insert(0, "description", description);
        }

        // The exporter does not see that a list's items of a reference type may be null: only the property's annotation says so.
        if (context.PropertyInfo?.AttributeProvider is PropertyInfo property && schema["items"] is JsonObject items && items["type"] is JsonValue itemType
            && new NullabilityInfoContext().Create(property) is { } nullability
            && (nullability.ElementType ?? (nullability.GenericTypeArguments is [var argument] ? argument : null))?.ReadState == NullabilityState.Nullable)
        {
            items["type"] = new JsonArray(itemType.GetValue<string>(), "null");
        }

        if (type.IsEnum && schema["enum"] is JsonArray values)
        {
            bool open = OpenEnums.IsOpen(type);
            string? unknown = open ? JsonSerializer.SerializeToNode(Enum.Parse(type, OpenEnums.UnknownMember), type, options)!.GetValue<string>() : null;
            schema.Remove("enum");
            schema["oneOf"] = new JsonArray([.. values
                .Where(value => value is null || value.GetValue<string>() != unknown)
                .Select(value => DescribeEnumValue(type, value, docs, options))]);
            if (open)
            {
                schema["x-dumpminer-open"] = true;
            }
        }

        return schema;
    }

    private static JsonObject DescribeEnumValue(Type enumType, JsonNode? value, XmlDocumentation docs, JsonSerializerOptions options)
    {
        if (value is null)
        {
            return new JsonObject { ["type"] = "null" };
        }

        var field = enumType.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Single(f => JsonSerializer.SerializeToNode(f.GetValue(null), enumType, options)!.GetValue<string>() == value.GetValue<string>());
        var entry = new JsonObject { ["const"] = value.DeepClone() };
        if (docs.Member(field) is { } description)
        {
            entry["description"] = description;
        }

        return entry;
    }
}
