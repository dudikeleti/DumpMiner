// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DumpMiner.Serialization;

/// <summary>
/// Enums of the JSON contract that may gain values in a minor version of a format. Such an enum has an
/// <c>Unknown = -1</c> member for a value written by a later version: reading may produce it, writing never does.
/// The other contract enums are closed: a new value there is a new major version.
/// </summary>
public static class OpenEnums
{
    /// <summary>The member each open enum has for a value it does not know.</summary>
    public const string UnknownMember = "Unknown";

    /// <summary>True when <paramref name="type"/> is an open enum.</summary>
    public static bool IsOpen(Type type) =>
        type.IsEnum
        && type.GetField(UnknownMember, BindingFlags.Public | BindingFlags.Static) is { } unknown
        && Convert.ToInt64(unknown.GetRawConstantValue(), System.Globalization.CultureInfo.InvariantCulture) == -1;
}

/// <summary>
/// Reads an unknown string of an open enum as its Unknown member and refuses to write Unknown; every other value goes
/// through the converter the enum declares, so known values are spelled exactly as in the published format.
/// </summary>
internal sealed class OpenEnumConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => OpenEnums.IsOpen(typeToConvert);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        Type declared = typeToConvert.GetCustomAttribute<JsonConverterAttribute>()?.ConverterType
            ?? throw new InvalidOperationException($"The open enum {typeToConvert.Name} declares no JSON converter.");
        JsonConverter converter = Activator.CreateInstance(declared) switch
        {
            JsonConverterFactory factory => factory.CreateConverter(typeToConvert, options)!,
            JsonConverter direct => direct,
            _ => throw new InvalidOperationException($"{declared.Name} is not a JSON converter."),
        };
        return (JsonConverter)Activator.CreateInstance(typeof(OpenEnumConverter<>).MakeGenericType(typeToConvert), converter, options)!;
    }
}

internal sealed class OpenEnumConverter<TEnum>(JsonConverter<TEnum> declared, JsonSerializerOptions options) : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    private static readonly TEnum Unknown = Enum.Parse<TEnum>(OpenEnums.UnknownMember);

    private readonly Dictionary<string, TEnum> _known = Spellings(declared, options);

    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String
            ? _known.GetValueOrDefault(reader.GetString()!, Unknown)
            : throw new JsonException($"A {typeof(TEnum).Name} value must be a string.");

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        if (EqualityComparer<TEnum>.Default.Equals(value, Unknown))
        {
            throw new JsonException($"{typeof(TEnum).Name}.{OpenEnums.UnknownMember} stands for a value read from a later version and is never written.");
        }

        declared.Write(writer, value, options);
    }

    private static Dictionary<string, TEnum> Spellings(JsonConverter<TEnum> declared, JsonSerializerOptions options)
    {
        var known = new Dictionary<string, TEnum>(StringComparer.Ordinal);
        var buffer = new ArrayBufferWriter<byte>();
        foreach (TEnum value in Enum.GetValues<TEnum>())
        {
            if (EqualityComparer<TEnum>.Default.Equals(value, Unknown))
            {
                continue;
            }

            buffer.ResetWrittenCount();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                declared.Write(writer, value, options);
            }

            var reader = new Utf8JsonReader(buffer.WrittenSpan);
            reader.Read();
            known.Add(reader.GetString()!, value);
        }

        return known;
    }
}
