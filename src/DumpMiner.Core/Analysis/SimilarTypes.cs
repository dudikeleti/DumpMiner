// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>Finds the types a person may have meant by a name that no object has: <c>Order</c> for <c>Shop.Sales.Order</c>.</summary>
internal static class SimilarTypes
{
    private const int MaxListed = 5;

    // A shorter part of a name is in too many names to say anything.
    private const int ShortestPart = 3;

    /// <summary>The names that resemble <paramref name="name"/>, closest first; none when it is itself among them.</summary>
    /// <param name="name">The name asked for.</param>
    /// <param name="types">The full names of the types there are.</param>
    public static IReadOnlyList<string> To(string name, IEnumerable<string> types)
    {
        string simple = SimpleName(name);
        (string Type, int Distance)[] similar =
        [
            .. types.Distinct(StringComparer.Ordinal).Select(type => (Type: type, Distance: DistanceOf(type))).Where(static t => t.Distance is not null)
                .Select(static t => (t.Type, t.Distance!.Value)),
        ];
        return Array.Exists(similar, static s => s.Distance == 0) ? []
            : [.. similar.OrderBy(static s => s.Distance).ThenByDescending(s => SharedStart(s.Type)).ThenBy(static s => s.Type.Length).ThenBy(static s => s.Type, StringComparer.Ordinal).Take(MaxListed).Select(static s => s.Type)];

        // How much of the namespace and of the types it is nested in is the same.
        int SharedStart(string type) => type.AsSpan(0, type.AsSpan().CommonPrefixLength(name)).LastIndexOfAny('.', '+') + 1;

        int? DistanceOf(string type)
        {
            string typeSimple = SimpleName(type);
            return type == name ? 0
                : type.Equals(name, StringComparison.OrdinalIgnoreCase) ? 1
                : typeSimple.Equals(simple, StringComparison.OrdinalIgnoreCase) ? 2
                : simple.Length > ShortestPart && IsOneSlipFrom(typeSimple, simple) ? 3
                : simple.Length >= ShortestPart && typeSimple.Contains(simple, StringComparison.OrdinalIgnoreCase) ? 4
                : null;
        }
    }

    // Whether one letter that was added, left out, changed or swapped with the next one turns a name into the other.
    private static bool IsOneSlipFrom(ReadOnlySpan<char> name, ReadOnlySpan<char> typed)
    {
        while (name.Length > 0 && typed.Length > 0 && Same(name[..1], typed[..1]))
        {
            name = name[1..];
            typed = typed[1..];
        }

        return (name.Length - typed.Length) switch
        {
            0 => name.Length > 0 && (Same(name[1..], typed[1..]) || (name.Length > 1 && Same(name[..1], typed[1..2]) && Same(name[1..2], typed[..1]) && Same(name[2..], typed[2..]))),
            1 => Same(name[1..], typed),
            -1 => Same(name, typed[1..]),
            _ => false,
        };

        static bool Same(ReadOnlySpan<char> one, ReadOnlySpan<char> other) => one.Equals(other, StringComparison.OrdinalIgnoreCase);
    }

    // The name without its namespace, the types it is nested in and its generic arguments.
    private static string SimpleName(string name)
    {
        // A compiler-generated name starts with a '<' that opens no arguments, as in Shop.Cart+<>c.
        int arguments = name.IndexOf('<', StringComparison.Ordinal);
        ReadOnlySpan<char> open = arguments > 0 && name[arguments - 1] is not ('+' or '.') ? name.AsSpan(0, arguments) : name;
        return open[(open.LastIndexOfAny('.', '+') + 1)..].ToString();
    }
}
