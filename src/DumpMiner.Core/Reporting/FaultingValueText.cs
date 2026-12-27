// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Says in words what was null or zero where an exception was thrown, where it came from and what shows it.</summary>
internal static class FaultingValueText
{
    /// <summary>Writes a paragraph on the value and a list of the places that held it.</summary>
    public static void Write(FaultingValue value, TextWriter writer)
    {
        var c = CultureInfo.InvariantCulture;
        string missing = value.Missing == MissingValue.Zero ? "zero" : "null";
        string where = value.Source is { } source ? string.Create(c, $"{Escape(value.Method)}, {Escape(source.File)}:{source.Line}") : Escape(value.Method);
        writer.WriteLine();
        writer.WriteLine($"**{Escape(value.Expression)}** was {missing} in {where}: {Joined(value.Basis.Select(Shows))}.{(value.SetSince ? " It has a value in the dump, so the program set one after the exception was thrown." : string.Empty)}");
        if (value.Sources.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"The {missing} came from:");
            writer.WriteLine();
            foreach (ValueSource held in value.Sources)
            {
                writer.WriteLine($"- {Place(held)}");
            }
        }

        if (value.From is { } from)
        {
            writer.WriteLine();
            writer.WriteLine($"That is the result of {Escape(from)}; the dump does not show which part of it was {missing}.");
        }

        string Shows(FaultingValueBasis basis) => basis switch
        {
            FaultingValueBasis.Read => $"the dump still shows it {missing}",
            FaultingValueBasis.Instruction => $"the instruction that failed read its {missing} from there",
            FaultingValueBasis.Exception => "the exception says that it was refused",
            FaultingValueBasis.OnlyCandidate => "nothing else in the statement can throw this exception",
            var other => Words(other),
        };
    }

    private static string Place(ValueSource held)
    {
        string name = Escape(held.Name);
        string of = held.Method is { } method ? $" of {Escape(method)}" : string.Empty;
        string through = held.Property is { } property ? $", which the property {Escape(property)} returns" : string.Empty;
        return held.Kind switch
        {
            ValueSourceKind.Field when held.Holder is { } holder => $"the field {name}{(through.Length > 0 ? through + "," : through)} of the {Escape(holder.Type)} at {holder.Address}",
            ValueSourceKind.Field => $"the field {name}{through}",
            ValueSourceKind.Static => $"the static field {name}{through}",
            ValueSourceKind.Element => $"the element {name}",
            ValueSourceKind.Argument => $"the argument {name}{of}",
            ValueSourceKind.Local => $"the local variable {name}{of}",
            ValueSourceKind.Captured => $"the captured variable {name}{of}",
            ValueSourceKind.Return => $"what {name} gave back",
            ValueSourceKind.Cast => $"an object that is no {name}",
            var other => $"{Words(other)} {name}{of}",
        };
    }

    private static string Joined(IEnumerable<string> parts) => parts.ToList() switch
    {
        [var only] => only,
        [.. var first, var last] => $"{string.Join(", ", first)}, and {last}",
        _ => string.Empty,
    };
}
