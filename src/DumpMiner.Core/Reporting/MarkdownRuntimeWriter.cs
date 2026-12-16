// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>
/// Writes a runtime report as Markdown, for people: the domains with their loader heaps and the code heaps, or one type's
/// method table, slots, interfaces and static fields.
/// </summary>
public static class MarkdownRuntimeWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(RuntimeReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        HeapListHeader.Write(report.Type is { } named ? $"Runtime type {Escape(named.Name)}" : "Runtime domains and loader heaps", report.Dump, report.Status, report.ReasonCode, writer);
        foreach (string note in report.Notes)
        {
            writer.WriteLine($"- {Escape(note)}");
        }

        if (report.Domains is { } domains)
        {
            foreach (RuntimeDomain domain in domains)
            {
                writer.WriteLine();
                string name = domain.Kind == RuntimeDomainKind.Application ? $"Domain {domain.Id}{(domain.Name is { } n ? $" ({Escape(n)})" : string.Empty)}" : $"{Words(domain.Kind)} domain";
                writer.WriteLine(string.Create(Invariant, $"## {name}: {domain.Address}, {domain.Modules:N0} modules"));
                if (domain.SharesHeaps)
                {
                    writer.WriteLine();
                    writer.WriteLine("It has no loader heap of its own: it uses those of a domain above.");
                }
                else
                {
                    WriteHeaps(domain.Heaps, writer);
                }
            }

            foreach (CodeManager manager in report.CodeManagers ?? [])
            {
                writer.WriteLine();
                writer.WriteLine($"## JIT code manager {manager.Address}");
                WriteHeaps(manager.Heaps, writer);
            }
        }

        if (report.Type is { } type)
        {
            WriteType(type, writer);
        }

        HeapListHeader.WriteFooter(report.Tool, report.SchemaVersion, writer);
    }

    private static void WriteHeaps(IReadOnlyList<LoaderHeap> heaps, TextWriter writer)
    {
        writer.WriteLine();
        if (heaps.Count == 0)
        {
            writer.WriteLine("No heap.");
            return;
        }

        writer.WriteLine("| Kind | Heaps | Size | In the dump |");
        writer.WriteLine("| --- | --- | --- | --- |");
        foreach (IGrouping<LoaderHeapKind, LoaderHeap> kind in heaps.GroupBy(static h => h.Kind))
        {
            writer.WriteLine(string.Create(Invariant, $"| {Words(kind.Key)} | {kind.Count():N0} | {Size(kind.Sum(static h => h.Size))} | {Size(kind.Sum(static h => h.InDumpBytes))} |"));
        }

        writer.WriteLine(string.Create(Invariant, $"| Total | {heaps.Count:N0} | {Size(heaps.Sum(static h => h.Size))} | {Size(heaps.Sum(static h => h.InDumpBytes))} |"));
    }

    private static void WriteType(RuntimeType type, TextWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine($"- Method table: {type.MethodTable}");
        if (type.CanonicalMethodTable is { } canonical)
        {
            writer.WriteLine($"- Canonical method table: {canonical}");
        }

        if (type.EEClass is { } eeClass)
        {
            writer.WriteLine($"- EEClass: {eeClass}");
        }

        if (type.Parent is { } parent)
        {
            writer.WriteLine($"- Parent: {Escape(parent.Name)} ({parent.MethodTable})");
        }

        if (type.Module is { } module)
        {
            writer.WriteLine($"- Module: {module.Address}{(module.File is { } file ? $" ({Escape(file)})" : string.Empty)}");
        }

        writer.WriteLine(string.Create(Invariant, $"- Base size: {type.BaseSize:N0} bytes (0x{type.BaseSize:x}){(type.ComponentSize > 0 ? $", {type.ComponentSize:N0} per element" : string.Empty)}; {(type.ContainsPointers ? "holds" : "holds no")} references"));
        if (type.Methods is { } methods)
        {
            writer.WriteLine(string.Create(Invariant, $"- Methods: {methods:N0}; interfaces in the interface map: {type.InterfaceCount:N0}"));
        }

        if (type.InstanceFields is { } instance)
        {
            writer.WriteLine(string.Create(Invariant, $"- Fields: {instance:N0} instance, {type.StaticFields:N0} static, {type.ThreadStaticFields:N0} thread-static"));
        }

        if (type.Interfaces.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## Interfaces");
            writer.WriteLine();
            foreach (string name in type.Interfaces)
            {
                writer.WriteLine($"- {Escape(name)}");
            }
        }

        WriteStatics("Static fields", type.Statics, writer);
        WriteStatics("Thread-static fields", type.ThreadStatics, writer);
        if (type.Slots is { Count: > 0 } slots)
        {
            writer.WriteLine();
            writer.WriteLine("## Slots");
            writer.WriteLine();
            writer.WriteLine("| Slot | Entry | Method descriptor | Code | Method |");
            writer.WriteLine("| --- | --- | --- | --- | --- |");
            foreach (RuntimeSlot slot in slots)
            {
                writer.WriteLine(string.Create(Invariant, $"| {(slot.Slot is { } number ? number.ToString(Invariant) : "none")} | {slot.Entry ?? "none"} | {slot.MethodDesc ?? "unknown"} | {Words(slot.Code)} | {Escape(slot.Method ?? "unknown")} |"));
            }
        }
    }

    private static void WriteStatics(string title, IReadOnlyList<StaticField> fields, TextWriter writer)
    {
        if (fields.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine($"## {title}");
        writer.WriteLine();
        writer.WriteLine("| Field | Type | Where | Value |");
        writer.WriteLine("| --- | --- | --- | --- |");
        foreach (StaticField field in fields)
        {
            if (field.Values.Count == 0)
            {
                writer.WriteLine($"| {Escape(field.Name)} | {Escape(field.Type ?? "unknown")} | no thread has it | |");
            }

            foreach (StaticValue value in field.Values)
            {
                string where = value.ManagedThreadId is { } thread ? string.Create(Invariant, $"thread {thread}") : $"domain {value.Domain}";
                writer.WriteLine($"| {Escape(field.Name)} | {Escape(field.Type ?? (value.Kind == ObjectValueKind.Reference ? "reference" : "unknown"))} | {where} | {Escape(Text(value))} |");
            }
        }
    }

    private static string Text(StaticValue value) => value switch
    {
        { Location: null } => "no storage yet",
        { Kind: ObjectValueKind.Reference, Address: null } => "null",
        { Kind: ObjectValueKind.Reference } => $"{value.Address} ({value.ObjectType})",
        { Kind: ObjectValueKind.Struct, Fields: { } fields } => string.Join(", ", fields.Select(static f => $"{f.Name} = {(f.Kind == ObjectValueKind.Struct ? MarkdownObjectWriter.StructText(f.StructNote) : f.Value ?? f.Address ?? "null")}")),
        { Kind: ObjectValueKind.Struct } => $"a struct at {value.Location}",
        { Value: { } text } => value.EnumMember is { } member ? $"{text} ({member})" : text,
        _ => "unreadable",
    };
}
