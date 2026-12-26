// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Analysis;

/// <summary>
/// What to give a language model of a report that is longer than it reads, such as that of a process in which hundreds of
/// threads handle an exception: the most important findings, each with the first few of the evidence that looks alike.
/// </summary>
public static class ReportExcerpt
{
    /// <summary>The most subjects of a kind and pieces of evidence of a kind given of one finding or rule.</summary>
    public const int Alike = 5;

    /// <summary>The findings with the one to look at first in front: causes before what they lead to, then the surest, then the most severe.</summary>
    public static IEnumerable<Finding> MostImportantFirst(IEnumerable<Finding> findings) => findings
        .OrderBy(static f => f.Role)
        .ThenByDescending(static f => f.Confidence)
        .ThenByDescending(static f => f.Severity);

    /// <summary>The first <paramref name="most"/> pieces of evidence of each kind among <paramref name="ids"/>, in their order.</summary>
    public static string[] FirstEvidence(AnalysisReport report, IEnumerable<string> ids, int most = Alike) =>
        FirstOfEachKind(ids, id => report.Evidence.TryGetValue(id, out Evidence? evidence) ? evidence.GetType() : typeof(Evidence), most);

    /// <summary>The first <paramref name="most"/> items of each kind, in their order.</summary>
    public static T[] FirstOfEachKind<T, TKind>(IEnumerable<T> items, Func<T, TKind> kindOf, int most = Alike)
        where TKind : notnull
    {
        Dictionary<TKind, int> seen = [];
        return [.. items.Where(item => (seen[kindOf(item)] = seen.GetValueOrDefault(kindOf(item)) + 1) <= most)];
    }

    /// <summary>
    /// The result of <paramref name="make"/> for the largest number up to <paramref name="most"/> with which it
    /// <paramref name="fits"/>, and for 1 when none does. A larger number has to give a longer result.
    /// </summary>
    public static T Longest<T>(int most, Func<int, T> make, Func<T, bool> fits)
    {
        int fitting = Math.Min(1, most);
        T longest = make(fitting);
        while (fitting < most)
        {
            int half = fitting + ((most - fitting + 1) / 2);
            T longer = make(half);
            (fitting, most, longest) = fits(longer) ? (half, most, longer) : (fitting, half - 1, longest);
        }

        return longest;
    }
}
