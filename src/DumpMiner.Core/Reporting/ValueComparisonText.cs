// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;
using static DumpMiner.Reporting.MarkdownReportWriter;

namespace DumpMiner.Reporting;

/// <summary>Says in words what sets the objects without a value apart from the others of their type, and how to list them.</summary>
internal static class ValueComparisonText
{
    /// <summary>Writes a table of what the objects share, or why there is none, and the command that lists them.</summary>
    /// <param name="comparison">The comparison.</param>
    /// <param name="dumpPath">The path of the dump, for the command.</param>
    /// <param name="writer">Where to write.</param>
    public static void Write(ValueComparisonEvidence comparison, string dumpPath, TextWriter writer)
    {
        var c = CultureInfo.InvariantCulture;
        string missing = comparison.Missing == MissingValue.Zero ? "0" : "null";
        long others = comparison.Count - comparison.CountMissing - comparison.CountNotRead;
        if (comparison.Used.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"The code used {string.Join(", ", comparison.Used.Select(static o => $"{Escape(o.Type)} at {o.Address}"))}.{(comparison.NoTraits == NoTraitsReason.SetSince ? " It has a value in the dump, so the program set one after the exception was thrown." : string.Empty)}");
        }

        if (comparison.CountNotRead > 0)
        {
            writer.WriteLine();
            writer.WriteLine(string.Create(c, $"The dump lacks the field of {comparison.CountNotRead:N0} of the objects."));
        }

        if (comparison.Traits.Count > 0)
        {
            bool used = comparison.Traits.Any(static t => t.Used is not null);
            writer.WriteLine();
            writer.WriteLine(string.Create(c, $"| | {comparison.CountMissing:N0} with {missing} | {others:N0} others |{(used ? comparison.Used.Count == 1 ? " The one used |" : " All that were used |" : string.Empty)}"));
            writer.WriteLine($"|---|---:|---:|{(used ? "---|" : string.Empty)}");
            foreach (SharedTrait trait in comparison.Traits)
            {
                writer.WriteLine(string.Create(c, $"| {Say(trait)} | {trait.Count:N0} | {trait.CountOfOthers:N0} |{(used ? trait.Used == true ? " yes |" : " no |" : string.Empty)}"));
            }
        }
        else if (Without(comparison) is { } reason)
        {
            writer.WriteLine();
            writer.WriteLine(reason);
        }

        if (comparison.Query is { } query)
        {
            writer.WriteLine();
            writer.WriteLine("To list them:");
            WriteCode([Command(query, dumpPath)], writer);
        }
    }

    private static string? Without(ValueComparisonEvidence comparison) => comparison.NoTraits switch
    {
        null => "Nothing in their other fields sets them apart from the others.",
        NoTraitsReason.TooFewObjects => "There are too few objects to tell what sets these apart from chance.",
        _ => null,
    };

    private static string Say(SharedTrait trait)
    {
        string field = Escape(trait.Field);
        return trait.Kind switch
        {
            TraitKind.Value => $"{field} is {MarkdownHeapQueryWriter.Value(trait.Value!)}",
            TraitKind.Null => $"{field} is null",
            TraitKind.Type => $"{field} is an object of {Escape(trait.Value!.Text!)}",
            TraitKind.Empty => $"{field} is empty",
            TraitKind.Negative => $"{field} is negative",
            var other => $"{field}: {Words(other)}",
        };
    }

    private static string Command(HeapQuery query, string dumpPath) =>
        $"dumpminer query \"{dumpPath}\" --type \"{query.From!.Type}\"{(query.From.Derived ? " --derived" : string.Empty)}{string.Concat(query.Where!.Select(static w => $" --where \"{w.Write()}\""))}{string.Concat((query.Show ?? []).Select(static s => $" --show {s}"))}";
}
