// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.CrashContract;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// What the living objects of a <see cref="ComparedProgram"/> say of each other, in <c>facts.crashes[].comparison</c>:
/// how many there are, how many miss the value, and how many share each trait.
/// </summary>
internal static class ComparisonFacts
{
    /// <returns>No objects when there is nothing to compare.</returns>
    public static JsonObject Of(ComparedProgram program)
    {
        IReadOnlyList<object?> objects = program.Objects;
        ValueSource key = program.Label.Sources.Single(static s => s.Key);
        bool elements = key.Kind == SourceKind.Element;
        ObjectMember? member = elements ? null : new ObjectMember(key.Name[(key.Name.LastIndexOf('.') + 1)..]);
        ILookup<bool, object?> byMissing = objects.ToLookup(Misses);
        return new JsonObject
        {
            ["elements"] = elements,
            ["type"] = elements || objects.Count == 0 ? null : TypeName(objects[0]!.GetType()),
            ["objects"] = objects.Count,
            ["missing"] = byMissing[true].Count(),
            ["objectsWithField"] = program.ObjectsWithField.Count,
            ["missingWithField"] = program.ObjectsWithField.Count(Misses),
            ["traits"] = new JsonArray([.. program.Traits.Select(t => (JsonNode)Of(t, [.. byMissing[true]!], [.. byMissing[false]!]))]),
        };

        bool Misses(object? of) => IsMissing(member is null ? of : member.Of(of!));
    }

    private static JsonObject Of(Trait trait, IReadOnlyList<object> missing, IReadOnlyList<object> others)
    {
        ObjectMember member = new(trait.Field);
        Func<object?, bool> has = Has(trait.Kind, [.. missing.Select(member.Of)]);
        return new JsonObject
        {
            ["kind"] = trait.Kind.ToString().ToLowerInvariant(),
            ["field"] = trait.Field,
            ["shared"] = missing.Count(o => has(member.Of(o))),
            ["others"] = others.Count(o => has(member.Of(o))),
        };
    }

    private static Func<object?, bool> Has(TraitKind kind, IReadOnlyList<object?> values)
    {
        switch (kind)
        {
            case TraitKind.Value:
                object? common = values.MaxBy(v => values.Count(other => Same(v, other)));
                return v => Same(v, common);
            case TraitKind.Null:
                return static v => v is null;
            case TraitKind.Type:
                Type? type = values.MaxBy(v => values.Count(other => other?.GetType() == v?.GetType()))?.GetType();
                return v => v?.GetType() == type;
            case TraitKind.Empty:
                return static v => v is ICollection { Count: 0 };
            case TraitKind.Negative:
                return static v => v is IConvertible number && number.ToDecimal(CultureInfo.InvariantCulture) < 0;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    /// <summary>Texts and numbers are the same when they are equal, and objects of a class when they are one object.</summary>
    private static bool Same(object? a, object? b) => a is null || b is null || (a is not string && !a.GetType().IsValueType) ? ReferenceEquals(a, b) : a.Equals(b);

    private static bool IsMissing(object? value) => value switch
    {
        null => true,
        int number => number == 0,
        long number => number == 0,
        _ => false,
    };

    /// <summary>The name a report gives the type: with its arguments, and without their number.</summary>
    private static string TypeName(Type type) => type.IsGenericType
        ? $"{type.Namespace}.{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>"
        : type.FullName!;
}
