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
            writer.WriteLine($"- Size: {SizeAndPlace(heapObject)}");
        }

        if (report.MethodTable is { } methodTable)
        {
            string module = report.TypeModule is { } file ? $", defined in {Escape(file)}" : ", module not recorded";
            string token = report.TypeToken is { } typeToken ? $", token {typeToken}" : string.Empty;
            writer.WriteLine($"- Type: method table {methodTable}{module}{token}");
        }

        if (report.Header is { } objectHeader)
        {
            writer.WriteLine($"- Header: {objectHeader.Value}, {HeaderText(objectHeader)}");
            if (objectHeader.Monitor is { } monitor)
            {
                writer.WriteLine($"- Monitor: {MonitorText(monitor)}");
            }
        }

        if (report.Retained is { } retained)
        {
            writer.WriteLine($"- Retains: {RetainedText(retained)}");
        }

        if (report.Saved is { } saved)
        {
            writer.WriteLine($"- Saved: {SavedText(saved)} to {Escape(saved.Path)}");
        }

        if (report.Exception is { } exception)
        {
            for (ExceptionDetail? detail = exception; detail is not null; detail = detail.InnerException)
            {
                string line = string.Create(Invariant, $"{detail.Type}: {detail.Message ?? "(no message)"} (HRESULT 0x{detail.HResult:x8})");
                string header = detail == exception
                    ? (detail.FrameCount == 0 ? $"{line}, never thrown or its stack was cleared" : line)
                    : $"Inner: {line}";
                MarkdownReportWriter.WriteStack(detail.Frames, detail.FrameCount, detail.FrameCountIsLowerBound, header, writer);
            }
        }

        if (report.Delegate is { } calls)
        {
            writer.WriteLine();
            string count = calls.InvocationCount == 1 ? "Calls 1 method" : string.Create(Invariant, $"Calls {calls.InvocationCount:N0} methods, in this order");
            string shown = calls.Invocations.Count == calls.InvocationCount
                ? string.Empty
                : calls.Invocations.Count == 0 ? ", none shown" : string.Create(Invariant, $", {calls.Invocations[0].Index:N0} to {calls.Invocations[^1].Index:N0} shown");
            writer.WriteLine($"{count}{shown}.");
            if (calls.Invocations.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine("| # | Method | On |");
                writer.WriteLine("| ---: | --- | --- |");
                foreach (DelegateInvocation invocation in calls.Invocations)
                {
                    string method = invocation.Method is { } called
                        ? $"{Escape(called.Name)}{(called.Module is { } module ? $" ({Escape(module)})" : string.Empty)}"
                        : "not named by the runtime (a dynamic method or a stub)";
                    string calledOn = invocation.Target is { } on ? $"{on.Address} ({Escape(on.Type)})" : "no object (static)";
                    writer.WriteLine(string.Create(Invariant, $"| {invocation.Index:N0} | {method} | {calledOn} |"));
                }
            }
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
        writer.WriteLine("| Offset | Field | Type | Value |");
        writer.WriteLine("| ---: | --- | --- | --- |");
        foreach (ObjectField field in fields)
        {
            string name = field.DeclaringType is { } declaring ? $"{field.Name} (of {declaring})" : field.Name;
            string type = field.Type ?? (field.Kind == ObjectValueKind.Reference ? string.Empty : "?");
            writer.WriteLine(string.Create(Invariant, $"| 0x{field.Offset:x} | {Escape(name)} | {Escape(type)} | {Value(field.Kind, field.Value, field.EnumMember, field.Address, field.ObjectType)} |"));
        }
    }

    // "hash code 12345678", "sync block 3, hash code 42, finalizer suppressed".
    private static string HeaderText(ObjectHeader header)
    {
        List<string> parts = [header.Content switch
        {
            HeaderContent.Empty => "nothing recorded",
            HeaderContent.ThinLock => "thin lock",
            HeaderContent.HashCode => string.Create(Invariant, $"hash code {header.HashCode}"),
            HeaderContent.SyncBlock => string.Create(Invariant, $"sync block {header.SyncBlockIndex}"),
            _ => Words(header.Content),
        }];
        if (header.Content == HeaderContent.SyncBlock)
        {
            parts.Add(header.HashCode is { } hash ? string.Create(Invariant, $"hash code {hash}")
                : header.HashCodeKnown ? "no hash code"
                : "hash code unknown (dumps of .NET 10 and earlier do not describe sync blocks)");
        }

        if (header.FinalizerSuppressed)
        {
            parts.Add("finalizer suppressed");
        }

        return string.Join(", ", parts);
    }

    // "held by thread 6 (OS 0x5f5), entered once, through lock 0x7f12".
    private static string MonitorText(ObjectMonitor monitor)
    {
        string owner = monitor.Owner is { } thread ? $"thread {MarkdownReportWriter.Thread(thread)}"
            : monitor.OwnerThreadId is { } id ? string.Create(Invariant, $"managed thread {id}, which the dump does not list")
            : "a thread the dump does not list";
        string times = monitor.Acquisitions == 1 ? "entered once" : string.Create(Invariant, $"entered {monitor.Acquisitions:N0} times");
        return $"held by {owner}, {times}{(monitor.Lock is { } lockObject ? $", through System.Threading.Lock {lockObject}" : string.Empty)}";
    }

    // "4.2 KB in 12 objects, held by 0x7f12 (Shop.Cart)", "nothing: no root reaches it".
    private static string RetainedText(ObjectRetained retained)
    {
        if (!retained.Live)
        {
            return "nothing: no root reaches it, so the garbage collector will free it";
        }

        string holder = retained.Dominator is { } dominator ? $"kept alive through {dominator.Address} ({Escape(dominator.Type)})"
            : retained.Root is { Kind: RootKind.Multiple } ? "kept alive by several roots, none alone"
            : retained.Root is { } root ? $"kept alive by the {Words(root.Kind)} root {Escape(root.Name ?? "?")}"
            : "holder unknown";
        return string.Create(Invariant, $"{Size(retained.Bytes)} in {retained.Objects:N0} objects, {holder}");
    }

    // "1.2 KB of its text as UTF-8", "4 KB of its elements", "48 bytes of its memory, header first".
    private static string SavedText(SavedObject saved) => saved.Content switch
    {
        SavedContent.Text => $"{Size(saved.Bytes)} of its text as UTF-8",
        SavedContent.Elements => $"{Size(saved.Bytes)} of its elements as they are in memory",
        _ => $"{Size(saved.Bytes)} of its memory as the heap stores it, header word first",
    };

    // "0x7f12 (System.String)", "null", "2 (Running)", "42", "(struct)".
    internal static string Value(ObjectValueKind kind, string? value, string? enumMember, string? address, string? objectType) => kind switch
    {
        ObjectValueKind.Reference => address is null ? "null" : $"{address} ({Escape(objectType ?? HeapGraph.UnknownType)})",
        ObjectValueKind.Struct => "(struct)",
        _ when value is null => "(unreadable)",
        _ when enumMember is not null => $"{Escape(value)} ({Escape(enumMember)})",
        _ => Escape(value),
    };
}
