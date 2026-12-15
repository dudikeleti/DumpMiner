// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;

namespace DumpMiner.Mcp;

/// <summary>
/// The bounds and defaults of tool arguments, declared once on the argument records: a number's
/// <see cref="RangeAttribute"/>, a list's <see cref="LengthAttribute"/> and each property's initial value. The input
/// schema publishes them as <c>minimum</c>, <c>maximum</c>, <c>minItems</c>, <c>maxItems</c> and <c>default</c>, and a
/// call outside them is refused before the tool runs, so an agent reads the limits the server applies.
/// </summary>
internal static class ArgumentBounds
{
    // An argument record as created without arguments: its properties hold their defaults.
    private static readonly ConcurrentDictionary<Type, object> Defaults = new();

    /// <summary>Adds the bounds and the default of the property <paramref name="context"/> describes to its <paramref name="schema"/>.</summary>
    public static void Describe(JsonSchemaExporterContext context, JsonObject schema)
    {
        if (context.PropertyInfo is not { } property)
        {
            return;
        }

        if (Range(property) is { } range)
        {
            schema["minimum"] = Number(range.Minimum);
            if (Number(range.Maximum) is { } maximum)
            {
                schema["maximum"] = maximum;
            }
        }

        if (Length(property) is { } length)
        {
            schema["minItems"] = length.MinimumLength;
            schema["maxItems"] = length.MaximumLength;
        }

        if (!property.IsRequired && DefaultOf(property) is { } value)
        {
            schema["default"] = JsonSerializer.SerializeToNode(value, property.PropertyType, property.Options);
        }
    }

    /// <summary>Refuses <paramref name="arguments"/> when one is outside its bounds.</summary>
    /// <exception cref="ArgumentException">An argument is outside its bounds; the message names it and them.</exception>
    public static void Check<T>(T arguments, JsonTypeInfo<T> type)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        foreach (JsonPropertyInfo property in type.Properties)
        {
            object? value = property.Get?.Invoke(arguments);
            if (Range(property) is { } range && value is not null)
            {
                double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                double minimum = Convert.ToDouble(range.Minimum, CultureInfo.InvariantCulture);
                double maximum = Convert.ToDouble(range.Maximum, CultureInfo.InvariantCulture);
                if (number < minimum || number > maximum)
                {
                    throw new ArgumentException(Bounds(property.Name, range.Minimum, range.Maximum, value));
                }
            }

            if (Length(property) is { } length && value is ICollection items
                && (items.Count < length.MinimumLength || items.Count > length.MaximumLength))
            {
                throw new ArgumentException(Bounds($"the number of {property.Name}", length.MinimumLength, length.MaximumLength, items.Count));
            }
        }
    }

    private static string Bounds(string name, object minimum, object maximum, object value) =>
        Number(maximum) is null
            ? string.Create(CultureInfo.InvariantCulture, $"{name} must be {minimum} or more; it is {value}.")
            : string.Create(CultureInfo.InvariantCulture, $"{name} must be from {minimum} to {maximum}; it is {value}.");

    private static RangeAttribute? Range(JsonPropertyInfo property) =>
        property.AttributeProvider?.GetCustomAttributes(typeof(RangeAttribute), inherit: false) is [RangeAttribute range, ..] ? range : null;

    private static LengthAttribute? Length(JsonPropertyInfo property) =>
        property.AttributeProvider?.GetCustomAttributes(typeof(LengthAttribute), inherit: false) is [LengthAttribute length, ..] ? length : null;

    // A bound as a JSON number; null for an unbounded maximum.
    private static JsonNode? Number(object bound) => bound switch
    {
        int value => value,
        double value when double.IsInfinity(value) => null,
        double value => value,
        _ => throw new InvalidOperationException($"An argument's bound must be an int or a double, not {bound.GetType()}."),
    };

    private static object? DefaultOf(JsonPropertyInfo property) =>
        property.Get?.Invoke(Defaults.GetOrAdd(property.DeclaringType, static type => Activator.CreateInstance(type)!));
}
