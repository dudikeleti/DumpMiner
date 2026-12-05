// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

/// <summary>
/// Builds the published JSON Schema of the report from the contract types and their XML documentation, so the
/// types are the single source of truth.
/// </summary>
internal static class ReportSchemaGenerator
{
    public static string Generate()
    {
        var options = AnalysisJsonContext.Default.Options;
        var docs = XmlDocumentation.For(typeof(AnalysisReport).Assembly);
        var exporterOptions = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, node) => Describe(context, node, docs, options),
        };

        JsonObject schema = options.GetJsonSchemaAsNode(typeof(AnalysisReport), exporterOptions).AsObject();
        schema.Insert(0, "$schema", "https://json-schema.org/draft/2020-12/schema");
        schema.Insert(1, "$id", AnalysisReportSchema.Id);
        schema.Insert(2, "title", "DumpMiner analysis report");
        schema["properties"]!["schemaVersion"]!["const"] = AnalysisReport.CurrentSchemaVersion;

        return schema.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
    }

    private static JsonNode Describe(JsonSchemaExporterContext context, JsonNode node, XmlDocumentation docs, JsonSerializerOptions options)
    {
        if (node is not JsonObject schema)
        {
            return node;
        }

        Type type = Nullable.GetUnderlyingType(context.TypeInfo.Type) ?? context.TypeInfo.Type;
        string? description = context.PropertyInfo?.AttributeProvider is System.Reflection.MemberInfo member
            ? docs.Member(member)
            : docs.Type(type);
        if (description is not null)
        {
            schema.Insert(0, "description", description);
        }

        if (type.IsEnum && schema["enum"] is JsonArray values)
        {
            schema.Remove("enum");
            schema["oneOf"] = new JsonArray([.. values.Select(value => DescribeEnumValue(type, value, docs, options))]);
        }

        return schema;
    }

    private static JsonObject DescribeEnumValue(Type enumType, JsonNode? value, XmlDocumentation docs, JsonSerializerOptions options)
    {
        if (value is null)
        {
            return new JsonObject { ["type"] = "null" };
        }

        var field = enumType.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Single(f => JsonSerializer.SerializeToNode(f.GetValue(null), enumType, options)!.GetValue<string>() == value.GetValue<string>());
        var entry = new JsonObject { ["const"] = value.DeepClone() };
        if (docs.Member(field) is { } description)
        {
            entry["description"] = description;
        }

        return entry;
    }
}
