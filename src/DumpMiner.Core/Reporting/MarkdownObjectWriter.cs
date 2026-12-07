// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Rules;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes an object report as Markdown, for people: the object, then a table of its fields or elements, or its text.</summary>
public static class MarkdownObjectWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(ObjectReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine(report.Target is { } target
            ? $"# {Escape(target.Type)} at {target.Address}"
            : $"# Object in {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Target is { } heapObject)
        {
            string generation = heapObject.Generation is { } g ? $", in {Location(g)}" : string.Empty;
            string size = heapObject.Size < 1024
                ? string.Create(Invariant, $"{heapObject.Size:N0} bytes")
                : string.Create(Invariant, $"{HeapFindings.Bytes(heapObject.Size)} ({heapObject.Size:N0} bytes)");
            writer.WriteLine($"- Size: {size}{generation}");
        }

        if (report.Fields is { } fields)
        {
            writer.WriteLine();
            writer.WriteLine(fields.Count switch { 0 => "No fields.", 1 => "1 field.", var n => string.Create(Invariant, $"{n:N0} fields.") });
            WriteFields(fields, writer);
        }

        if (report.Elements is { } elements)
        {
            writer.WriteLine();
            string of = elements.ElementType is { } type ? $" of {Escape(type)}" : string.Empty;
            string shown = elements.Items.Count == elements.Length
                ? string.Empty
                : elements.Items.Count == 0 ? ", none shown" : string.Create(Invariant, $", {elements.Items[0].Index:N0} to {elements.Items[^1].Index:N0} shown");
            writer.WriteLine(string.Create(Invariant, $"{elements.Length:N0} elements{of}{shown}."));
            if (elements.Items.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine("| Index | Value |");
                writer.WriteLine("| ---: | --- |");
                foreach (ArrayElement element in elements.Items)
                {
                    string value = element.Kind == ObjectValueKind.Struct && element.Fields is { } inner
                        ? string.Join("; ", inner.Select(f => $"{Escape(f.Name)} = {Value(f.Kind, f.Value, f.EnumMember, f.Address, f.ObjectType)}"))
                        : Value(element.Kind, element.Value, element.EnumMember, element.Address, element.ObjectType);
                    writer.WriteLine(string.Create(Invariant, $"| {element.Index:N0} | {value} |"));
                }
            }
        }

        if (report.Text is { } text)
        {
            writer.WriteLine();
            string shown = text.Truncated && text.Value is { } cut ? string.Create(Invariant, $", the first {cut.Length:N0} shown") : string.Empty;
            writer.WriteLine(string.Create(Invariant, $"{text.Length:N0} characters{shown}."));
            if (text.Value is { Length: > 0 } value)
            {
                value = Visible(value);
                string fence = Fence(value);
                writer.WriteLine();
                writer.WriteLine(fence);
                writer.WriteLine(value);
                writer.WriteLine(fence);
            }
        }

        writer.WriteLine();
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.");
    }

    private static void WriteFields(IReadOnlyList<ObjectField> fields, TextWriter writer)
    {
        if (fields.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("| Field | Type | Value |");
        writer.WriteLine("| --- | --- | --- |");
        foreach (ObjectField field in fields)
        {
            string name = field.DeclaringType is { } declaring ? $"{field.Name} (of {declaring})" : field.Name;
            string type = field.Type ?? (field.Kind == ObjectValueKind.Reference ? string.Empty : "?");
            writer.WriteLine($"| {Escape(name)} | {Escape(type)} | {Value(field.Kind, field.Value, field.EnumMember, field.Address, field.ObjectType)} |");
        }
    }

    private static string Location(ObjectGeneration generation) => generation switch
    {
        ObjectGeneration.Gen0 => "generation 0",
        ObjectGeneration.Gen1 => "generation 1",
        ObjectGeneration.Gen2 => "generation 2",
        ObjectGeneration.Large => "the large object heap",
        ObjectGeneration.Pinned => "the pinned object heap",
        ObjectGeneration.Frozen => "a frozen segment",
        _ => Words(generation),
    };

    // "0x7f12 (System.String)", "null", "2 (Running)", "42", "(struct)".
    private static string Value(ObjectValueKind kind, string? value, string? enumMember, string? address, string? objectType) => kind switch
    {
        ObjectValueKind.Reference => address is null ? "null" : $"{address} ({Escape(objectType ?? HeapGraph.UnknownType)})",
        ObjectValueKind.Struct => "(struct)",
        _ when value is null => "(unreadable)",
        _ when enumMember is not null => $"{Escape(value)} ({Escape(enumMember)})",
        _ => Escape(value),
    };
}
