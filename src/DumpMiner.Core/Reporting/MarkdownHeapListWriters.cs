// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a GC handle report as Markdown, for people: the handles by kind, then one page of them.</summary>
public static class MarkdownHandleWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(HandleReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        HeapListHeader.Write("GC handles", report.Dump, report.Status, report.ReasonCode, writer);
        if (report.Handles is not { } handles)
        {
            return;
        }

        writer.WriteLine(string.Create(Invariant, $"- Handles: {report.Kinds.Sum(k => k.Count):N0}{(report.Kinds.Count > 0 ? $" ({string.Join(", ", report.Kinds.Select(k => string.Create(Invariant, $"{Words(k.Kind)} {k.Count:N0}")))})" : string.Empty)}"));
        writer.WriteLine();
        writer.WriteLine(HeapListHeader.Listed(handles.Skip, handles.Items.Count, handles.Total, "handles", "No handle passes the filters."));
        if (handles.Items.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("| Handle | Kind | Object | Size | Type |");
            writer.WriteLine("| --- | --- | --- | --- | --- |");
            foreach (GCHandleEntry handle in handles.Items)
            {
                string kind = handle switch
                {
                    { ReferenceCount: { } count } => string.Create(Invariant, $"{Words(handle.Kind)}, count {count:N0}"),
                    { Dependent: { } dependent } => $"{Words(handle.Kind)}, keeps {dependent.Address} ({Escape(dependent.Type)}) alive",
                    _ => Words(handle.Kind),
                };
                writer.WriteLine(string.Create(Invariant, $"| {handle.Address} | {kind} | {handle.Target?.Address ?? "none"} | {handle.TargetSize:N0} | {(handle.Target is { } target ? Escape(target.Type) : string.Empty)} |"));
            }
        }

        HeapListHeader.WriteFooter(report.Tool, report.SchemaVersion, writer);
    }
}

/// <summary>Writes a finalizer queue report as Markdown, for people: the counts, the types, then one page of objects.</summary>
public static class MarkdownFinalizerQueueWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(FinalizerQueueReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        HeapListHeader.Write("Finalization queues", report.Dump, report.Status, report.ReasonCode, writer);
        if (report.Objects is not { } objects)
        {
            return;
        }

        writer.WriteLine($"- Finalizer thread: {(report.FinalizerThread is { } thread ? MarkdownReportWriter.Thread(thread) : "not found")}");
        writer.WriteLine(string.Create(Invariant, $"- Queued for the finalizer thread: {report.Ready:N0} objects"));
        writer.WriteLine(string.Create(Invariant, $"- Registered for finalization, not queued: {report.Registered:N0} objects"));
        if (report.Types.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("| Type | Queued | Registered | Bytes |");
            writer.WriteLine("| --- | --- | --- | --- |");
            foreach (FinalizableType type in report.Types)
            {
                writer.WriteLine(string.Create(Invariant, $"| {Escape(type.Type)} | {type.Ready:N0} | {type.Registered:N0} | {Size(type.Bytes)} |"));
            }
        }

        writer.WriteLine();
        writer.WriteLine(HeapListHeader.Listed(objects.Skip, objects.Items.Count, objects.Total, "objects", "No object passes the filters."));
        if (objects.Items.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("| Address | Type | Size | Queued |");
            writer.WriteLine("| --- | --- | --- | --- |");
            foreach (FinalizableObject obj in objects.Items)
            {
                string size = SizeAndPlace(new Analysis.HeapObject(obj.Address, obj.Type, obj.Size, obj.Generation));
                writer.WriteLine($"| {obj.Address} | {Escape(obj.Type)} | {size} | {(obj.Ready ? "yes" : "no")} |");
            }
        }

        HeapListHeader.WriteFooter(report.Tool, report.SchemaVersion, writer);
    }
}

/// <summary>Writes a heap segment report as Markdown, for people: one row per segment.</summary>
public static class MarkdownSegmentWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(SegmentReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        HeapListHeader.Write("Heap segments", report.Dump, report.Status, report.ReasonCode, writer);
        if (report.Status == AnalysisStatus.Failed)
        {
            return;
        }

        string collector = report.Server == true ? string.Create(Invariant, $"server, {report.Heaps:N0} heaps") : "workstation";
        writer.WriteLine($"- Garbage collector: {collector}, {(report.Regions == true ? "regions" : "segments")}");
        string unit = report.Regions == true ? "regions" : "segments";
        writer.WriteLine(string.Create(Invariant, $"- Committed: {Size(report.Kinds.Sum(k => k.CommittedBytes))} in {report.Segments.Total:N0} {unit}"));
        writer.WriteLine();
        writer.WriteLine($"| Kind | {char.ToUpperInvariant(unit[0])}{unit[1..]} | Allocated | Committed | Reserved |");
        writer.WriteLine("| --- | --- | --- | --- | --- |");
        foreach (SegmentKindTotal kind in report.Kinds)
        {
            writer.WriteLine(string.Create(Invariant, $"| {Words(kind.Kind)} | {kind.Count:N0} | {Size(kind.AllocatedBytes)} | {Size(kind.CommittedBytes)} | {Size(kind.ReservedBytes)} |"));
        }

        // Only a page that is not the whole list says which part of it it is.
        HeapSegmentList segments = report.Segments;
        bool paged = segments.Skip > 0 || segments.Truncated;
        if (paged)
        {
            writer.WriteLine();
            writer.WriteLine(HeapListHeader.Listed(segments.Skip, segments.Items.Count, segments.Total, unit, $"No {unit}."));
        }

        if (!paged || segments.Items.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("| Segment | Heap | Kind | Objects | Allocated | Committed | Reserved |");
            writer.WriteLine("| --- | --- | --- | --- | --- | --- | --- |");
            foreach (HeapSegment segment in segments.Items)
            {
                writer.WriteLine(string.Create(Invariant,
                    $"| {segment.Address} | {segment.Heap} | {Words(segment.Kind)} | {segment.Start} to {segment.Allocated} | {Size(segment.AllocatedBytes)} | {Size(segment.CommittedBytes)} | {Size(segment.ReservedBytes)} |"));
            }
        }

        HeapListHeader.WriteFooter(report.Tool, report.SchemaVersion, writer);
    }
}

/// <summary>Writes an exception list as Markdown, for people: the types, then one page of exceptions.</summary>
public static class MarkdownExceptionListWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(ExceptionListReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        HeapListHeader.Write("Exceptions on the heap", report.Dump, report.Status, report.ReasonCode, writer);
        if (report.Exceptions is not { } exceptions)
        {
            return;
        }

        if (report.Types.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("| Type | Objects | Live |");
            writer.WriteLine("| --- | --- | --- |");
            foreach (ExceptionTypeCount type in report.Types)
            {
                writer.WriteLine(string.Create(Invariant, $"| {Escape(type.Type)} | {type.Count:N0} | {type.Live:N0} |"));
            }
        }

        writer.WriteLine();
        writer.WriteLine(HeapListHeader.Listed(exceptions.Skip, exceptions.Items.Count, exceptions.Total, "exceptions", "No exception passes the filters."));
        foreach (ExceptionEntry exception in exceptions.Items)
        {
            writer.WriteLine();
            string state = exception switch
            {
                { Thread: { } thread } => $"thrown on thread {MarkdownReportWriter.Thread(thread)}",
                { Live: true } => "live",
                _ => "garbage",
            };
            writer.WriteLine($"- {exception.Address} {Escape(exception.Type)}, {state}, HRESULT 0x{exception.HResult:x8}");
            if (exception.Message is { } message)
            {
                writer.WriteLine($"  - Message: {Escape(Visible(message))}");
            }

            if (exception.KeptThrowSite is { } first)
            {
                writer.WriteLine($"  - {(exception.ThrowSite is null ? "Thrown" : "First thrown")} in {Escape(first)}, by the stack that .NET kept as text");
            }

            if (exception.ThrowSite is { } site)
            {
                writer.WriteLine(string.Create(Invariant, $"  - Thrown in {Escape(site.Name)}, {exception.FrameCount:N0} frames"));
            }

            if (exception.InnerException is { } inner)
            {
                writer.WriteLine($"  - Inner exception: {inner}");
            }
        }

        writer.WriteLine();
        writer.WriteLine(string.Create(Invariant, $"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}. Measured in {report.Timing.TotalMs:0} ms."));
    }
}

/// <summary>The parts the heap list writers share.</summary>
internal static class HeapListHeader
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static void Write(string title, DumpSummary dump, AnalysisStatus status, OutcomeReason? reason, TextWriter writer)
    {
        writer.WriteLine($"# {title} of {Escape(Path.GetFileName(dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(dump.Path)} ({dump.OS}, {dump.Architecture})");
        writer.WriteLine($"- Status: {Words(status)}{(reason is { } code ? $", {Words(code)}" : string.Empty)}");
    }

    // "Handles 51 to 100 of 230."
    public static string Listed(int skip, int shown, long total, string noun, string none) => (skip, shown, total) switch
    {
        (_, _, 0) => none,
        (0, var count, var all) when count == all => string.Create(Invariant, $"{all:N0} {noun}."),
        (0, var count, var all) => string.Create(Invariant, $"The first {count:N0} of {all:N0} {noun}."),
        (var first, 0, var all) => string.Create(Invariant, $"{all:N0} {noun}; none after the first {first:N0}."),
        var (first, count, all) => string.Create(Invariant, $"{char.ToUpperInvariant(noun[0])}{noun[1..]} {first + 1:N0} to {first + count:N0} of {all:N0}."),
    };

    public static void WriteFooter(ToolInfo tool, string schemaVersion, TextWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine($"{tool.Name} {tool.Version}, report format {schemaVersion}.");
    }
}
