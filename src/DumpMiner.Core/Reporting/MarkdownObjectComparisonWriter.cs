// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes an object comparison as Markdown, for people: the two objects, the verdict, then the fields side by side or the elements that differ.</summary>
public static class MarkdownObjectComparisonWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="comparison"/> to <paramref name="writer"/>.</summary>
    public static void Write(ObjectComparison comparison, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine(comparison is { Left: { } l, Right: { } r }
            ? $"# {l.Address} and {r.Address} compared"
            : $"# Objects in {Escape(Path.GetFileName(comparison.Dump.Path))} compared");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(comparison.Dump.Path)} ({comparison.Dump.OS}, {comparison.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(comparison.Status)}{(comparison.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (comparison is { Left: { } left, Right: { } right })
        {
            writer.WriteLine($"- Left: {Escape(left.Type)}, {SizeAndPlace(Heap(left))}, method table {left.MethodTable}");
            writer.WriteLine($"- Right: {Escape(right.Type)}, {SizeAndPlace(Heap(right))}, method table {right.MethodTable}");
            writer.WriteLine($"- Result: {Result(comparison)}");
        }

        if (comparison.Fields is { } fields && fields.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("| Field | Left | Right | Same |");
            writer.WriteLine("| --- | --- | --- | --- |");
            foreach (FieldComparison field in fields)
            {
                string name = field.DeclaringType is { } declaring ? $"{field.Name} (of {declaring})" : field.Name;
                writer.WriteLine($"| {Escape(name)} | {Value(field.Left)} | {Value(field.Right)} | {Same(field.Equal)} |");
            }
        }

        if (comparison.Elements is { } elements)
        {
            writer.WriteLine();
            writer.WriteLine(elements.LeftLength == elements.RightLength
                ? string.Create(Invariant, $"Both arrays have {elements.LeftLength:N0} elements.")
                : string.Create(Invariant, $"The left array has {elements.LeftLength:N0} elements, the right {elements.RightLength:N0}."));
            if (elements.Items.Count > 0)
            {
                string more = elements.NextElement is { } next ? string.Create(Invariant, $"; more from index {next:N0}") : string.Empty;
                writer.WriteLine();
                writer.WriteLine(string.Create(Invariant, $"Elements that differ, {elements.Items[0].Index:N0} to {elements.Items[^1].Index:N0}{more}:"));
                writer.WriteLine();
                writer.WriteLine("| Index | Left | Right | Same |");
                writer.WriteLine("| ---: | --- | --- | --- |");
                foreach (ElementDifference item in elements.Items)
                {
                    writer.WriteLine(string.Create(Invariant, $"| {item.Index:N0} | {Value(item.Left)} | {Value(item.Right)} | {Same(item.Equal)} |"));
                }
            }
        }

        if (comparison.Text is { } text)
        {
            writer.WriteLine();
            writer.WriteLine(text.LeftLength == text.RightLength
                ? string.Create(Invariant, $"Both strings have {text.LeftLength:N0} characters.")
                : string.Create(Invariant, $"The left string has {text.LeftLength:N0} characters, the right {text.RightLength:N0}."));
            if (text.FirstDifference is { } first)
            {
                writer.WriteLine(string.Create(Invariant, $"They first differ at index {first:N0}."));
            }
        }

        writer.WriteLine();
        writer.WriteLine($"{comparison.Tool.Name} {comparison.Tool.Version}, report format {comparison.SchemaVersion}.");
    }

    private static HeapObject Heap(ComparedObject obj) => new(obj.Address, obj.Type, obj.Size, obj.Generation);

    // "equal", "3 differences, of the same type", "nothing compared: a string and an array".
    private static string Result(ObjectComparison comparison)
    {
        string type = comparison.SameType == true ? "same type" : "different types";
        if (comparison.Compared == ComparedContent.None)
        {
            return $"not compared ({type}): an array compares only with an array of its type or of references, a string with a string, and other objects with each other";
        }

        long differences = comparison.Differences ?? 0;
        long notCompared = comparison.NotCompared ?? 0;
        string result = comparison.Equal switch
        {
            true => "equal",
            false => differences == 1 ? "1 difference" : string.Create(Invariant, $"{differences:N0} differences"),
            null => "no difference found",
        };
        string unread = notCompared == 0 ? string.Empty : string.Create(Invariant, $", {notCompared:N0} not compared because the dump lacks their memory or the fields of a struct are not listed");
        return $"{result} ({type}){unread}";
    }

    private static string Same(bool? equal) => equal switch { true => "yes", false => "no", null => "unknown" };

    private static string Value(ObjectField? field) => field is null
        ? "(none)"
        : MarkdownObjectWriter.Value(field.Kind, field.Value, field.EnumMember, field.Address, field.ObjectType);

    private static string Value(ArrayElement? element) => element switch
    {
        null => "(none)",
        { Kind: ObjectValueKind.Struct, Fields: { } inner } => string.Join("; ", inner.Select(f => $"{Escape(f.Name)} = {MarkdownObjectWriter.Value(f.Kind, f.Value, f.EnumMember, f.Address, f.ObjectType)}")),
        _ => MarkdownObjectWriter.Value(element.Kind, element.Value, element.EnumMember, element.Address, element.ObjectType),
    };
}
