// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DumpMiner.Analysis;

/// <summary>Reads evidence of a kind this version does not know as <see cref="UnknownEvidence"/>.</summary>
internal sealed class TolerantEvidenceConverter : JsonConverter<Evidence>
{
    private static readonly FrozenDictionary<string, Type> Kinds = typeof(Evidence)
        .GetCustomAttributes<JsonDerivedTypeAttribute>()
        .ToFrozenDictionary(a => (string)a.TypeDiscriminator!, a => a.DerivedType, StringComparer.Ordinal);

    public override Evidence Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement evidence = document.RootElement;
        string kind = String(evidence, "kind");
        return Kinds.TryGetValue(kind, out Type? type)
            ? (Evidence)evidence.Deserialize(options.GetTypeInfo(type))!
            : new UnknownEvidence { Kind = kind, Title = String(evidence, "title") };
    }

    public override void Write(Utf8JsonWriter writer, Evidence value, JsonSerializerOptions options) =>
        throw new NotSupportedException("Tolerant options only read; write with the serializer context.");

    private static string String(JsonElement evidence, string name) =>
        evidence.ValueKind == JsonValueKind.Object && evidence.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new JsonException($"Evidence needs a string '{name}'.");
}
