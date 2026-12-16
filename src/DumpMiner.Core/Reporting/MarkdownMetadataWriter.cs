// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a metadata report as Markdown, for people: the module and its references and types, or one type's members.</summary>
public static class MarkdownMetadataWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(MetadataReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# {Escape(report.Type?.Declaration ?? report.Module?.AssemblyName ?? report.Item?.Name ?? report.Target)}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Module is { } module)
        {
            writer.WriteLine($"- Module: {Escape(module.Name)} at {module.ImageBase}, MVID {module.Mvid}");
        }

        if (report.Source is { } source)
        {
            writer.WriteLine($"- Metadata: read from {MarkdownDecompileWriter.SourceText(source)}");
        }

        if (report.WithheldStrings > 0)
        {
            writer.WriteLine(string.Create(Invariant, $"- Strings withheld: {report.WithheldStrings:N0}"));
        }

        foreach (string note in report.Notes)
        {
            writer.WriteLine($"- {Escape(note)}");
        }

        if (report.Module is { Attributes.Count: > 0 } assembly && report.Type is null)
        {
            Attributes(writer, "Assembly attributes", assembly.Attributes);
        }

        if (report.References is { } references)
        {
            writer.WriteLine();
            writer.WriteLine("## References");
            writer.WriteLine();
            writer.WriteLine("| Token | Assembly | Version | Public key token | Loaded |");
            writer.WriteLine("| --- | --- | --- | --- | --- |");
            foreach (MetadataAssemblyReference reference in references)
            {
                writer.WriteLine($"| {reference.Token} | {Escape(reference.Name)} | {reference.Version ?? "-"} | {reference.PublicKeyToken ?? "-"} | {(reference.Loaded ? "yes" : "no")} |");
            }
        }

        if (report.Types is { } types)
        {
            writer.WriteLine();
            writer.WriteLine("## Types");
            writer.WriteLine();
            writer.WriteLine(Listed(types));
            if (types.Items.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine("| Token | Declaration | Base type | Method table | Fields | Methods | Properties | Events | Nested |");
                writer.WriteLine("| --- | --- | --- | --- | ---: | ---: | ---: | ---: | ---: |");
                foreach (MetadataTypeEntry type in types.Items)
                {
                    writer.WriteLine(string.Create(Invariant, $"| {type.Token} | {Escape(type.Name)}: {Escape(type.Declaration)} | {Escape(type.BaseType ?? "-")} | {type.MethodTable ?? "not loaded"} | {type.Fields} | {type.Methods} | {type.Properties} | {type.Events} | {type.NestedTypes} |"));
                }
            }
        }

        if (report.Type is { } detail)
        {
            Type(writer, detail);
        }

        writer.WriteLine();
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.");
    }

    private static void Type(TextWriter writer, MetadataType type)
    {
        writer.WriteLine();
        writer.WriteLine($"- Type: {Escape(type.Name)}, {Words(type.Kind)}, metadata token {type.Token}");
        writer.WriteLine($"- Base type: {Escape(type.BaseType ?? "none")}{(type.Interfaces.Count > 0 ? $"; implements {Escape(string.Join(", ", type.Interfaces))}" : string.Empty)}");
        writer.WriteLine(string.Create(Invariant, $"- Layout: {Words(type.Layout.Kind)}{(type.Layout.Packing > 0 ? $", packing {type.Layout.Packing}" : string.Empty)}{(type.Layout.Size > 0 ? $", size {type.Layout.Size}" : string.Empty)}"));
        writer.WriteLine($"- Method table: {type.MethodTable ?? "none: the runtime never loaded the type"}");
        MetadataMembers members = type.Members;
        if (members.Skip > 0 || members.Truncated)
        {
            int shown = members.Fields.Count + members.Methods.Count + members.Properties.Count + members.Events.Count + members.NestedTypes.Count;
            string which = shown == 0
                ? string.Create(Invariant, $"{members.Total:N0}; none after the first {members.Skip:N0}")
                : string.Create(Invariant, $"{members.Skip + 1:N0} to {members.Skip + shown:N0} of {members.Total:N0}");
            writer.WriteLine($"- Members: {which}, counting the fields, methods, properties, events and nested types in that order");
        }

        if (type.Attributes.Count > 0)
        {
            Attributes(writer, "Attributes", type.Attributes);
        }

        if (members.Fields.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## Fields");
            writer.WriteLine();
            writer.WriteLine("| Token | Declaration | Value | Offset |");
            writer.WriteLine("| --- | --- | --- | ---: |");
            foreach (MetadataField field in members.Fields)
            {
                writer.WriteLine(string.Create(Invariant, $"| {field.Token} | {Escape(WithAttributes(field.Declaration, field.Attributes))} | {Escape(field.Constant ?? "-")} | {(field.Offset is { } offset ? offset.ToString(Invariant) : "-")} |"));
            }
        }

        if (members.Methods.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## Methods");
            writer.WriteLine();
            writer.WriteLine("| Token | Declaration | RVA | Method descriptor | Compiled |");
            writer.WriteLine("| --- | --- | --- | --- | --- |");
            foreach (MetadataMethod method in members.Methods)
            {
                string compiled = method.Compiled switch { true => "yes", false => "no", null => "-" };
                writer.WriteLine($"| {method.Token} | {Escape(WithAttributes(method.Declaration, method.Attributes))} | {method.Rva ?? "-"} | {method.MethodDesc ?? "-"} | {compiled} |");
            }
        }

        if (members.Properties.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## Properties");
            writer.WriteLine();
            writer.WriteLine("| Token | Declaration | Getter | Setter |");
            writer.WriteLine("| --- | --- | --- | --- |");
            foreach (MetadataProperty property in members.Properties)
            {
                writer.WriteLine($"| {property.Token} | {Escape(WithAttributes(property.Declaration, property.Attributes))} | {property.Getter ?? "-"} | {property.Setter ?? "-"} |");
            }
        }

        if (members.Events.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## Events");
            writer.WriteLine();
            writer.WriteLine("| Token | Declaration | Add | Remove |");
            writer.WriteLine("| --- | --- | --- | --- |");
            foreach (MetadataEvent @event in members.Events)
            {
                writer.WriteLine($"| {@event.Token} | {Escape(WithAttributes(@event.Declaration, @event.Attributes))} | {@event.Adder ?? "-"} | {@event.Remover ?? "-"} |");
            }
        }

        if (members.NestedTypes.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## Nested types");
            writer.WriteLine();
            foreach (MetadataNestedType nested in members.NestedTypes)
            {
                writer.WriteLine($"- {nested.Token} {Escape(nested.Name)}");
            }
        }
    }

    // "100 of 2,913 types, in metadata order." A later page says where it starts: "Types 101 to 200 of 2,913, in metadata order."
    private static string Listed(MetadataTypeList types) => (types.Skip, types.Items.Count) switch
    {
        (0, var shown) => string.Create(Invariant, $"{shown:N0} of {types.Total:N0} types, in metadata order."),
        (var skip, 0) => string.Create(Invariant, $"{types.Total:N0} types; none after the first {skip:N0}."),
        var (skip, shown) => string.Create(Invariant, $"Types {skip + 1:N0} to {skip + shown:N0} of {types.Total:N0}, in metadata order."),
    };

    private static void Attributes(TextWriter writer, string heading, IReadOnlyList<AttributeUse> attributes)
    {
        writer.WriteLine();
        writer.WriteLine($"## {heading}");
        writer.WriteLine();
        foreach (AttributeUse attribute in attributes)
        {
            writer.WriteLine($"- {Escape(Text(attribute))}");
        }
    }

    private static string WithAttributes(string declaration, IReadOnlyList<AttributeUse> attributes) =>
        attributes.Count == 0 ? declaration : $"{string.Concat(attributes.Select(a => $"[{Text(a)}] "))}{declaration}";

    private static string Text(AttributeUse attribute) =>
        attribute.Arguments.Length == 0 ? attribute.Type : $"{attribute.Type}({attribute.Arguments})";
}
