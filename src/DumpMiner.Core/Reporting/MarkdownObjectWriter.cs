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

            if (objectHeader.SyncBlock is { } syncBlock)
            {
                writer.WriteLine(string.Create(Invariant, $"- Sync block {syncBlock.Index}: {SyncBlockText(syncBlock, report.Target?.Address)}"));
            }
        }

        if (report.Retained is { } retained)
        {
            writer.WriteLine($"- Retains: {RetainedText(retained)}");
        }
        else if (report.ReasonCode == OutcomeReason.DumpDamaged)
        {
            writer.WriteLine("- Retains: not known. No root reaches it in what is left of the dump, and what kept it alive can be in the lost part.");
        }

        if (report.Saved is { } saved)
        {
            writer.WriteLine($"- Saved: {SavedText(saved)} to {Escape(saved.Path)}");
        }

        if (report.Exception is { } exception)
        {
            string inner = "";
            for (ExceptionDetail? detail = exception; detail is not null; detail = detail.InnerException)
            {
                string line = string.Create(Invariant, $"{detail.Type}: {detail.Message ?? "(no message)"} (HRESULT 0x{detail.HResult:x8})");
                string header = detail != exception ? $"{inner}{line}"
                    : detail is { FrameCount: 0, KeptStack: null } ? $"{line}, never thrown or its stack was cleared"
                    : line;
                MarkdownReportWriter.WriteException(detail, header, writer);
                inner = MarkdownReportWriter.Inner(detail);
                if (detail.FaultingValue is { } missing)
                {
                    FaultingValueText.Write(missing, writer);
                }
            }
        }

        if (report.Delegate?.Invocations is { } calls)
        {
            writer.WriteLine();
            string count = calls.Total == 1 ? "Calls 1 method" : string.Create(Invariant, $"Calls {calls.Total:N0} methods, in this order");
            string shown = calls.Items.Count == calls.Total
                ? string.Empty
                : calls.Items.Count == 0 ? ", none shown" : string.Create(Invariant, $", {calls.Items[0].Index:N0} to {calls.Items[^1].Index:N0} shown");
            writer.WriteLine($"{count}{shown}.");
            if (calls.Items.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine("| # | Method | Target |");
                writer.WriteLine("| ---: | --- | --- |");
                foreach (DelegateInvocation invocation in calls.Items)
                {
                    writer.WriteLine(string.Create(Invariant, $"| {invocation.Index:N0} | {MethodText(invocation)} | {TargetText(invocation)} |"));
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
            string shown = elements.Items.Count == elements.Total
                ? string.Empty
                : elements.Items.Count == 0 ? ", none shown" : string.Create(Invariant, $", {elements.Items[0].Index:N0} to {elements.Items[^1].Index:N0} shown");
            writer.WriteLine(string.Create(Invariant, $"{elements.Total:N0} elements{of}{shown}."));
            if (elements.Items.Count > 0)
            {
                writer.WriteLine();
                writer.WriteLine("| Index | Value |");
                writer.WriteLine("| ---: | --- |");
                foreach (ArrayElement element in elements.Items)
                {
                    writer.WriteLine(string.Create(Invariant, $"| {element.Index:N0} | {Value(element)} |"));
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

    // "App.Rules.Apply (App.dll)", "System.Linq.Enumerable.Take (System.Linq.dll), static",
    // "lambda_method1, emitted at run time by the DynamicMethod 0x7f12".
    private static string MethodText(DelegateInvocation invocation) => invocation switch
    {
        { Method: { } method } => $"{Escape(method.Name)}{(method.Module is { } module ? $" ({Escape(module)})" : string.Empty)}{(invocation.IsStatic == true ? ", static" : string.Empty)}",
        { MethodNote: DelegateMethodNote.EntryNotRead } => "not read: the dump does not hold this entry of the invocation list",
        { MethodNote: DelegateMethodNote.DynamicMethod, DynamicMethod: { } dynamic } =>
            $"{(dynamic.Name is { } name ? Escape(name) : "a method")}, emitted at run time by the DynamicMethod {dynamic.Address}",
        { MethodNote: DelegateMethodNote.NativeFunction, NativeFunction: { } function } => $"the native function at {function}, called through a stub the runtime made",
        { MethodNote: DelegateMethodNote.NotNamed } =>
            "not named: the runtime names no method at the code its `_methodPtr` and `_methodPtrAux` fields point to, and the delegate records no method descriptor or DynamicMethod",
        _ => "not named",
    };

    // "0x7f12 (App.Cart)", "0x7f12 (App.Range), bound as the static method's first argument", "none: a static method".
    private static string TargetText(DelegateInvocation invocation) => invocation switch
    {
        { Target: { } target, IsStatic: true } => $"{target.Address} ({Escape(target.Type)}), bound as the static method's first argument",
        { Target: { } target } => $"{target.Address} ({Escape(target.Type)})",
        { IsStatic: true } => "none: a static method",
        { IsStatic: false } => "none: each call passes the object first",
        _ => "none",
    };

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
            writer.WriteLine(string.Create(Invariant, $"| 0x{field.Offset:x} | {Escape(name)} | {Escape(type)} | {Value(field)} |"));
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
                : "hash code unknown (not read on .NET Framework, .NET before 8 or 32-bit .NET 8 to 10)");
        }

        if (header.FinalizerSuppressed)
        {
            parts.Add("finalizer suppressed");
        }

        if (header.StringChars is { } chars)
        {
            parts.Add(chars switch
            {
                StringCharsState.Undetermined => "characters not yet examined (bits 31-30)",
                StringCharsState.HighChars => "has a character from 0x80 up (bits 31-30)",
                StringCharsState.FastOps => "no character from 0x80 up (bits 31-30)",
                StringCharsState.SpecialSort => "no character from 0x80 up, one that sorts specially (bits 31-30)",
                _ => Words(chars),
            });
        }

        return string.Join(", ", parts);
    }

    // "SyncBlock 0x5600, monitor held by thread 6 (OS 0x5f5), recursion 1, 1 thread waiting, 0 in Monitor.Wait, COM none".
    private static string SyncBlockText(SyncBlockEntry entry, string? self)
    {
        List<string> parts = [];
        if (entry.SyncBlock is { } address)
        {
            parts.Add($"SyncBlock {address}");
        }

        if (entry.Free)
        {
            parts.Add("free: it belongs to no object, so the header is damaged");
            return string.Join(", ", parts);
        }

        if (entry.Target is { } target && target.Address != self)
        {
            parts.Add($"belongs to {target.Address} ({Escape(target.Type)}), so the header is damaged");
        }

        string owner = entry.Owner?.Thread is { } thread ? $"thread {MarkdownReportWriter.Thread(thread)}"
            : entry.Owner is { } gone ? $"the ended thread {gone.ThreadObject}"
            : "a thread the dump does not name";
        parts.Add(entry.Held ? string.Create(Invariant, $"monitor held by {owner}, recursion {entry.Recursion}") : "monitor not held");
        if (entry.Waiting is { } waiting)
        {
            parts.Add(string.Create(Invariant, $"{waiting:N0} {(waiting == 1 ? "thread" : "threads")} waiting"));
        }

        if (entry.PulsableThreads is { Count: > 0 } named)
        {
            parts.Add($"in Monitor.Wait: {string.Join(", ", named.Select(w => w.Thread is { } t ? $"thread {MarkdownReportWriter.Thread(t)}" : $"the ended thread {w.ThreadObject}"))}");
        }
        else if (entry.Pulsable is { } pulsable)
        {
            parts.Add(string.Create(Invariant, $"{pulsable:N0} in Monitor.Wait"));
        }

        if (entry.Lock is { } lockObject)
        {
            parts.Add($"System.Threading.Lock {lockObject}");
        }

        if (entry.Interop is { } interop)
        {
            string flags = string.Join(" ", new[] { (interop.ComCallableWrapper, "CCW"), (interop.RuntimeCallableWrapper, "RCW"), (interop.ClassFactory, "CF") }.Where(static f => f.Item1).Select(static f => f.Item2));
            parts.Add($"COM {(flags.Length == 0 ? "none" : flags)}");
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

    /// <summary>What a field holds: "0x7f12 (System.String)", "null", "2 (Running)", "42", "(struct with no fields)".</summary>
    internal static string Value(ObjectField field) => Value(field.Kind, field.Value, field.EnumMember, field.Address, field.ObjectType, field.StructNote);

    /// <summary>What an array element holds, as a field does; a struct as its fields, "key = 0x7f12 (System.String); value = 3".</summary>
    internal static string Value(ArrayElement element) => element is { Kind: ObjectValueKind.Struct, Fields: [_, ..] inner }
        ? string.Join("; ", inner.Select(f => $"{Escape(f.Name)} = {Value(f)}"))
        : Value(element.Kind, element.Value, element.EnumMember, element.Address, element.ObjectType, element.StructNote);

    private static string Value(ObjectValueKind kind, string? value, string? enumMember, string? address, string? objectType, StructNote? structNote) => kind switch
    {
        ObjectValueKind.Reference => address is null ? "null" : $"{address} ({Escape(objectType ?? HeapGraph.UnknownType)})",
        ObjectValueKind.Struct => StructText(structNote),
        _ when value is null => "(unreadable)",
        _ when enumMember is not null => $"{Escape(value)} ({Escape(enumMember)})",
        _ => Escape(value),
    };

    /// <summary>A struct whose fields are not listed, and why: "(struct with no fields)".</summary>
    internal static string StructText(StructNote? note) => note switch
    {
        StructNote.NoFields => "(struct with no fields)",
        StructNote.TooDeep => string.Create(Invariant, $"(struct nested {ObjectReader.MaxStructDepth + 1} levels deep: the fields of structs are listed {ObjectReader.MaxStructDepth} levels deep)"),
        StructNote.TypeNotDescribed => "(struct of a type the dump does not describe: its fields are not listed)",
        StructNote.NotLocated => "(struct: the runtime does not say where the elements are, so its fields were not read)",
        _ => "(struct: its fields are not listed)",
    };
}
