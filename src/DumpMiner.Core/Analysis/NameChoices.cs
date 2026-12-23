// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace DumpMiner.Analysis;

/// <summary>The names a type has, for a message about one it does not have.</summary>
internal static class NameChoices
{
    // An enum of error codes can have thousands of members, and generated code hundreds of fields.
    private const int MaxListed = 50;

    /// <summary>
    /// The names, in their order, separated by commas. Of more than a message can hold: those that resemble
    /// <paramref name="asked"/>, others, and how many there are besides.
    /// </summary>
    /// <remarks>
    /// The dumped program wrote these names, and metadata allows any text as a name: one with spaces could pass for a
    /// sentence of DumpMiner's own, and a condition cannot be typed with it, so it is only counted.
    /// </remarks>
    public static string Of(string asked, IReadOnlyCollection<string> names)
    {
        string[] plain = [.. names.Where(static n => !n.Any(static c => char.IsWhiteSpace(c) || char.IsControl(c)))];
        string[] listed = plain.Length <= MaxListed ? plain : [.. SimilarTypes.To(asked, plain).Union(plain, StringComparer.Ordinal).Take(MaxListed)];
        int others = names.Count - listed.Length;
        return string.Join(", ", others == 0 ? listed : [.. listed, string.Create(CultureInfo.InvariantCulture, $"and {others} more")]);
    }
}
