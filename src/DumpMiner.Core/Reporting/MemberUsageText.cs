// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Code;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Lists the code that sets a member, leaves it without a value, and uses it without a check.</summary>
internal static class MemberUsageText
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes a table for each kind of place, and what could not be searched.</summary>
    public static void Write(MemberUsage usage, TextWriter writer)
    {
        string missing = usage.Missing == MissingValue.Zero ? "0" : "null";
        string modules = usage.CountModules == 1 ? "the module" : string.Create(Invariant, $"the {usage.CountModules:N0} modules");
        if (usage.ModulesNotRead.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"Neither the dump nor this machine has the code of {string.Join(", ", usage.ModulesNotRead.Select(Escape))}, so it was not searched, and there can be more places than these.");
        }

        if (usage.Sets is { } sets)
        {
            Table(
                writer,
                "sets it",
                sets.Total,
                sets.Items,
                "Stores",
                static set => set.Expression is not { } value ? "whatever a method stores that it passes the field's address to"
                    : value == ExpressionText.Unnamed ? "a computed value"
                    : set.Parameter is { } parameter && parameter == value ? $"{Escape(value)}, its parameter"
                    : Escape(value));
        }

        if (usage.Creations is { Total: > 0 } creations)
        {
            Table(
                writer,
                $"creates an object and leaves it {missing}",
                creations.Total,
                creations.Items,
                "Creates",
                static creation => $"{Escape(creation.Type)}{(creation.Sometimes ? ", on some ways through the method" : string.Empty)}");
        }

        if (usage.Uses is { } uses)
        {
            Table(writer, $"uses it without a check for {missing} in the same method", uses.Total, uses.Items, "Uses", Say);
        }
        else
        {
            writer.WriteLine();
            writer.WriteLine($"A {Escape(usage.Type)} is never null, so no code has to check it.");
        }

        if (usage.NotFollowed.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"Not searched for a use without a check, as {(usage.NotFollowed.Count == 1 ? "it has" : "they have")} no code to read or too many ways through it: {string.Join(", ", usage.NotFollowed.Select(Escape))}.");
        }

        writer.WriteLine();
        writer.WriteLine($"This is the code of {modules} that the dump or this machine has. Reflection, serializers and native code can set the {(usage.Kind == MemberKind.Method ? "value" : "field")} too, and a caller may have checked it.");
        static void Table<T>(TextWriter to, string does, int total, IReadOnlyList<T> places, string what, Func<T, string> say)
            where T : CodeLocation
        {
            to.WriteLine();
            if (total == 0)
            {
                to.WriteLine($"No code was found that {does}.");
                return;
            }

            to.WriteLine(places.Count == total ? $"Code that {does}:" : string.Create(Invariant, $"Code that {does}, {places.Count:N0} of {total:N0} places:"));
            if (places.Count == 0)
            {
                return;
            }

            to.WriteLine();
            to.WriteLine($"| Method | At | {what} |");
            to.WriteLine("|---|---|---|");
            foreach (T place in places)
            {
                to.WriteLine($"| {Escape(place.Method)} | {At(place)} | {say(place)} |");
            }
        }
    }

    private static string Say(MemberUse use)
    {
        string expression = Escape(use.Expression);
        return use.Kind switch
        {
            MemberUseKind.Dereferenced when use.Target is { } target => $"{expression}, for {Escape(target)}",
            MemberUseKind.Dereferenced => $"{expression}, which has to be there",
            MemberUseKind.Divided => $"{expression}, to divide by it",
            MemberUseKind.Unwrapped => $"{expression}, for its value",
            MemberUseKind.Passed when use.Target is { } target => $"{expression}, which it passes to {Escape(target)}",
            var other => $"{expression}, {Words(other)}",
        };
    }

    private static string At(CodeLocation place) => place.Source is { } source
        ? string.Create(Invariant, $"{Escape(source.File)}:{source.Line}")
        : string.Create(Invariant, $"IL_{place.ILOffset:x4} in {Escape(place.Module)}");
}
