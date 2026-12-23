// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus;

/// <summary>
/// The fields <c>dumpminer fields</c> must list, for a scenario's facts: worked out by reflection in the living program,
/// with what each reference holds from the objects themselves.
/// </summary>
internal sealed class FieldLabels
{
    private const string Backing = ">k__BackingField";

    // Structs inside structs are listed down to here.
    private const int MaxDepth = 3;

    private readonly JsonArray _lists = [];

    /// <summary>The lists, as the scenario's facts hold them under <c>fields</c>.</summary>
    public JsonArray ToJson() => _lists;

    /// <summary>The fields of <paramref name="objects"/>, asked of <paramref name="type"/> and the types that derive from it.</summary>
    /// <param name="type">The type asked about.</param>
    /// <param name="objects">All its objects or, with a path, those the path leads to.</param>
    /// <param name="path">The field that leads from an object of the type to <paramref name="objects"/>.</param>
    public void Add(Type type, IEnumerable<object> objects, string? path = null)
    {
        SortedDictionary<string, Label> labels = new(StringComparer.Ordinal);
        foreach (IGrouping<Type, object> sameType in objects.GroupBy(static o => o.GetType()))
        {
            Add(labels, sameType.Key, [.. sameType], path is null ? type : null, path is null ? string.Empty : path + ".", nullable: false, depth: 0);
        }

        _lists.Add((JsonNode)new JsonObject { ["type"] = type.FullName, ["path"] = path, ["fields"] = new JsonArray([.. labels.Select(static l => (JsonNode)l.Value.ToJson(l.Key))]) });
    }

    private static void Add(SortedDictionary<string, Label> labels, Type holder, IReadOnlyList<object?> values, Type? seenAs, string prefix, bool nullable, int depth)
    {
        HashSet<string> taken = new(StringComparer.Ordinal);
        foreach (FieldInfo field in Fields(holder, seenAs))
        {
            string name = field.Name[0] == '<' && field.Name.EndsWith(Backing, StringComparison.Ordinal) ? field.Name.Substring(1, field.Name.Length - Backing.Length - 1) : field.Name;
            if (!taken.Add(name))
            {
                continue;
            }

            Type? inNullable = Nullable.GetUnderlyingType(field.FieldType);
            Type type = inNullable ?? field.FieldType;
            object?[] held = [.. values.Select(v => v is null ? null : field.GetValue(v))];
            bool isStruct = type.IsValueType && Kind(type) == "struct" && depth < MaxDepth;
            if (!isStruct || inNullable is not null)
            {
                if (!labels.TryGetValue(prefix + name, out Label? label))
                {
                    labels.Add(prefix + name, label = new Label(nullable || inNullable is not null || !type.IsValueType, type.IsEnum ? Enum.GetNames(type) : null));
                }

                label.Kinds.UnionWith(type.IsValueType || type == typeof(string) ? [Kind(type)] : held.Where(static h => h is not null).Select(static h => Kind(h!.GetType())));
            }

            if (isStruct)
            {
                Add(labels, type, held, null, prefix + name + ".", nullable || inNullable is not null, depth + 1);
            }
        }
    }

    // A query on a type means its own field, and its base types', where a derived type has another of the same name;
    // otherwise the most derived type's.
    private static IEnumerable<FieldInfo> Fields(Type type, Type? seenAs)
    {
        List<FieldInfo> fields = [];
        for (Type? declaring = type; declaring is not null; declaring = declaring.BaseType)
        {
            fields.AddRange(declaring.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        }

        return fields.OrderBy(f => seenAs is not null && f.DeclaringType!.IsAssignableFrom(seenAs) ? 0 : 1);
    }

    private static string Kind(Type type) => type switch
    {
        _ when type == typeof(string) => "text",
        { IsEnum: true } => "integer",
        _ when type == typeof(IntPtr) || type == typeof(UIntPtr) => "integer",
        _ when type == typeof(Guid) => "guid",
        _ when type == typeof(TimeSpan) => "duration",
        _ when type == typeof(DateTimeOffset) => "time",
#if !NETFRAMEWORK
        _ when type == typeof(DateOnly) || type == typeof(TimeOnly) => "time",
#endif
        _ => Type.GetTypeCode(type) switch
        {
            TypeCode.Boolean => "boolean",
            TypeCode.Char => "character",
            TypeCode.Single or TypeCode.Double or TypeCode.Decimal => "number",
            TypeCode.DateTime => "time",
            TypeCode.Object => type.IsValueType ? "struct" : "object",
            _ => "integer",
        },
    };

    private sealed class Label(bool nullable, string[]? members)
    {
        public SortedSet<string> Kinds { get; } = new(StringComparer.Ordinal);

        public JsonObject ToJson(string name) => new()
        {
            ["name"] = name,
            ["kinds"] = Array(Kinds),
            ["nullable"] = nullable,
            ["members"] = members is null ? null : Array(members),
        };

        private static JsonArray Array(IEnumerable<string> values) => new([.. values.Select(static v => (JsonNode)v)]);
    }
}
