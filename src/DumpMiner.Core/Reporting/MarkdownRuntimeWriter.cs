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
        if (type.Layout is { } layout)
        {
            WriteLayout(layout, writer);
        }

        if (type.Struct is { } shape)
        {
            WriteStruct(shape, writer);
        }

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

    private static void WriteLayout(MethodTableLayout layout, TextWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine("## Method table in memory");
        writer.WriteLine();
        writer.WriteLine(string.Create(Invariant, $"Read as {FormatName(layout.Format)} lays it out{(layout.FormatKnown ? string.Empty : ", the latest, since the dump does not tell the runtime's version")}; {layout.PointerSize * 8}-bit. Offsets from the method table's address, where an object's method table pointer points."));
        writer.WriteLine();
        writer.WriteLine("| Offset | Bytes | Member | Value | Leads to |");
        writer.WriteLine("| --- | --- | --- | --- | --- |");
        foreach (MethodTablePart part in layout.Parts)
        {
            string leads = part.TargetName is { } name ? $"{Escape(name)}{(part.Target is { } target ? $" ({target})" : string.Empty)}" : part.Target ?? string.Empty;
            writer.WriteLine(string.Create(Invariant, $"| {Offset(part.Offset)} | {part.Size} | {part.Member} | {part.Value ?? "not in the dump"} | {leads} |"));
        }

        foreach (MethodTablePart part in layout.Parts.Where(static p => p.Bits is not null))
        {
            writer.WriteLine();
            writer.WriteLine($"### {part.Member}, bit by bit");
            writer.WriteLine();
            writer.WriteLine("| Bits | Value | Name |");
            writer.WriteLine("| --- | --- | --- |");
            foreach (MethodTableBits run in part.Bits!)
            {
                string bits = run.High == run.Low ? run.High.ToString(Invariant) : string.Create(Invariant, $"{run.High}-{run.Low}");
                writer.WriteLine(string.Create(Invariant, $"| {bits} | {run.Value} | {run.Name ?? "unused"} |"));
            }
        }

        if (layout.GcDescriptor is { } descriptor)
        {
            writer.WriteLine();
            writer.WriteLine(descriptor.Repeats ? "The garbage collector reads, in each element:" : "The garbage collector reads references at:");
            writer.WriteLine();
            foreach (GcSeries series in descriptor.Series)
            {
                writer.WriteLine(descriptor.Repeats
                    ? string.Create(Invariant, $"- {series.Stored} at {Offset(series.Offset)}, then {series.Skip} bytes to skip")
                    : string.Create(Invariant, $"- {Offset(series.Offset)}, {(series.Size is { } size ? $"{size} bytes" : "to the end of the elements")}"));
            }
        }
    }

    private static void WriteStruct(StructShape shape, TextWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine("## As a struct");
        writer.WriteLine();
        writer.WriteLine(shape.Size is { } size
            ? string.Create(Invariant, $"{size:N0} bytes wherever it is stored, from its first field: a box puts them after its method table pointer, an array one copy after another, a field at the field's offset.")
            : shape.SizeNote == StructSizeNote.NoMetadata
                ? "Its size is not known: its type is laid out sequentially or explicitly, so its metadata's packing and size decide it, and neither the dump nor a file of the same build of its module holds that metadata (a heap dump of Windows leaves out images). Offsets from its first field."
                : "Its size is not known: the runtime laid it out otherwise than its fields tell. Offsets from its first field.");
        writer.WriteLine();
        writer.WriteLine("| Offset | Bytes | Field | Type |");
        writer.WriteLine("| --- | --- | --- | --- |");
        foreach (LayoutPart part in shape.Parts)
        {
            StructField? field = shape.Fields.FirstOrDefault(f => f.Name == part.Field);
            string type = part.Kind == LayoutPartKind.Padding ? string.Empty : Escape(field?.Type ?? (field?.Kind == ObjectValueKind.Reference ? "reference" : "unknown"));
            writer.WriteLine(string.Create(Invariant, $"| {Offset(part.Offset)} | {part.Size} | {(part.Kind == LayoutPartKind.Padding ? "padding" : Escape(part.Field ?? string.Empty))} | {type} |"));
        }
    }

    private static string FormatName(MethodTableFormat format) => format switch
    {
        MethodTableFormat.Framework => ".NET Framework",
        MethodTableFormat.Core1 => ".NET Core 1",
        MethodTableFormat.Core20 => ".NET Core 2.0",
        MethodTableFormat.Core21 => ".NET Core 2.1",
        MethodTableFormat.Core3 => ".NET Core 3",
        MethodTableFormat.Net5 => ".NET 5",
        MethodTableFormat.Net6 => ".NET 6",
        MethodTableFormat.Net7 => ".NET 7",
        MethodTableFormat.Net8 => ".NET 8",
        MethodTableFormat.Net9 => ".NET 9",
        MethodTableFormat.Net10 => ".NET 10",
        MethodTableFormat.Net11 => ".NET 11",
        _ => "a later runtime",
    };

    private static string Offset(long offset) => offset < 0 ? string.Create(Invariant, $"-{-offset}") : string.Create(Invariant, $"+{offset}");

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
                string where = value.ManagedThreadId is { } thread ? string.Create(Invariant, $"thread {thread}") : value.Domain is { } domain ? $"domain {domain}" : "each thread";
                writer.WriteLine($"| {Escape(field.Name)} | {Escape(field.Type ?? (value.Kind == ObjectValueKind.Reference ? "reference" : "unknown"))} | {where} | {Escape(Text(value))} |");
            }
        }
    }

    private static string Text(StaticValue value) => value switch
    {
        { NotRead: true } => "not read",
        { Location: null } => "no storage yet",
        { Kind: ObjectValueKind.Reference, Address: null } => "null",
        { Kind: ObjectValueKind.Reference } => $"{value.Address} ({value.ObjectType})",
        { Kind: ObjectValueKind.Struct, Fields: { } fields } => string.Join(", ", fields.Select(static f => $"{f.Name} = {(f.Kind == ObjectValueKind.Struct ? MarkdownObjectWriter.StructText(f.StructNote) : f.Value ?? f.Address ?? "null")}")),
        { Kind: ObjectValueKind.Struct } => $"a struct at {value.Location}",
        { Value: { } text } => value.EnumMember is { } member ? $"{text} ({member})" : text,
        _ => "unreadable",
    };
}
