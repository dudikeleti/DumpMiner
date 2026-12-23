// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes the answer to a heap query as Markdown, for people, with the question in words.</summary>
public static class MarkdownHeapQueryWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(HeapQueryReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# Heap query of {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Heap is { } heap)
        {
            WriteLiveHeap(heap, writer);
        }

        writer.WriteLine($"- Asked: {Escape(Describe(report.Query))}");
        if (report.Result is { } result)
        {
            Write(report.Query, result, writer);
        }

        writer.WriteLine();
        string measured = report.Heap is null ? string.Empty : string.Create(Invariant, $" Measured in {report.Timing.TotalMs:0} ms.");
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.{measured}");
    }

    /// <summary>The query in words: "live objects of App.Order and the types that derive from it, where Status is Paid, by TenantId".</summary>
    public static string Describe(HeapQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var text = new StringBuilder(query.From?.Liveness switch { Liveness.Dead => "dead objects", Liveness.All => "live and dead objects", _ => "live objects" });
        if (query.From is { Type: { } type } from)
        {
            text.Append(" of ").Append(type).Append(from.Derived ? " and the types that derive from it" : string.Empty);
        }

        if (query.From?.Generation is { } generation)
        {
            text.Append(' ').Append(MarkdownTypeWriter.Part(generation));
        }

        if (query.Where is { Count: > 0 } where)
        {
            text.Append(", where ").AppendJoin(" and ", where.Select(static c =>
                $"{c.Field} {QueryOperatorInfo.All.First(o => o.Operator == c.Op).Description} {(c.Value.Kind == System.Text.Json.JsonValueKind.String ? c.Value.ToString() : c.Value)}{(c.IgnoreCase ? " in any case" : string.Empty)}"));
        }

        if (query.GroupBy is { Count: > 0 } groupBy)
        {
            text.Append(", by ").AppendJoin(" and ", groupBy);
            if (query.MinCount is > 1 and var least)
            {
                text.Append(Invariant, $", from {least:N0} objects");
            }
        }

        string order = query.OrderBy ?? (query.IsGrouped ? HeapQueryOrder.Count : "size()");
        return text.Append(query.Descending == false ? ", smallest " : ", largest ").Append(order).Append(" first").ToString();
    }

    private static void Write(HeapQuery query, HeapQueryResult result, TextWriter writer)
    {
        if (result.DerivedNotExamined is > 0 and var derived)
        {
            writer.WriteLine(string.Create(Invariant, $"- Not looked at: {derived:N0} live objects of types that derive from {Escape(query.From!.Type!)}"));
        }

        if (result.NotRead > 0)
        {
            writer.WriteLine(string.Create(Invariant, $"- Not known: {result.NotRead:N0} objects that may match, because the dump lacks memory of a value the query compares"));
        }

        writer.WriteLine();
        writer.WriteLine((result.Matched.Count, result.Examined) switch
        {
            (_, 0) when query.From?.Type is { } type => $"There are no {(query.From.Liveness switch { Liveness.Dead => "dead", Liveness.All => "live or dead", _ => "live" })} objects of {Escape(type)}.{Similar(result.SimilarTypes)}",
            (0, var examined) => string.Create(Invariant, $"None of the {examined:N0} objects looked at matches."),
            var (matched, _) when query.Where is not { Count: > 0 } => string.Create(Invariant, $"{matched:N0} {(matched == 1 ? "object" : "objects")}, {Size(result.Matched.Bytes)} by {(matched == 1 ? "itself" : "themselves")}.{Total(query, result.Matched)}"),
            var (matched, examined) => string.Create(Invariant, $"{matched:N0} of the {examined:N0} objects looked at {(matched == 1 ? "matches" : "match")}, {Size(result.Matched.Bytes)} by {(matched == 1 ? "itself" : "themselves")}.{Total(query, result.Matched)}"),
        });
        if (result.Matched.Count == 0)
        {
            return;
        }

        if (result.Groups is { } groups)
        {
            WriteGroups(query, groups, writer);
        }

        if (result.Objects is { Items.Count: > 0 } objects)
        {
            WriteObjects(query, objects, severalTypes: result.Types.Total > 1, writer);
        }

        if (result.Holders is { Items.Count: > 0 } holders)
        {
            writer.WriteLine();
            writer.WriteLine("## What holds them");
            writer.WriteLine();
            writer.WriteLine("The fields and roots that reference them, directly or through collections, arrays and delegates. An object that two fields hold counts for both.");
            writer.WriteLine();
            writer.WriteLine("| Objects | Bytes | Held by |");
            writer.WriteLine("| ---: | ---: | --- |");
            foreach (HeapQueryHolder holder in holders.Items)
            {
                writer.WriteLine(string.Create(Invariant, $"| {holder.Count:N0} | {holder.Bytes:N0} | {Escape(holder.Name)}{(holder.Root is { } root ? $" ({Words(root)})" : string.Empty)} |"));
            }

            WriteMore(holders.Total, holders.Items.Count, "fields and roots", writer);
        }

        if (result.Types.Total > 1)
        {
            writer.WriteLine();
            writer.WriteLine("## Their types");
            writer.WriteLine();
            writer.WriteLine("| Objects | Bytes | Type |");
            writer.WriteLine("| ---: | ---: | --- |");
            foreach (HeapQueryType type in result.Types.Items)
            {
                writer.WriteLine(string.Create(Invariant, $"| {type.Count:N0} | {type.Bytes:N0} | {Escape(type.Name)} |"));
            }

            WriteMore(result.Types.Total, result.Types.Items.Count, "types", writer);
        }
    }

    private static void WriteGroups(HeapQuery query, HeapQueryGroups groups, TextWriter writer)
    {
        writer.WriteLine();
        string values = query.GroupBy!.Count == 1 ? (groups.Distinct == 1 ? "value" : "different values") : (groups.Distinct == 1 ? "combination of values" : "different combinations of values");
        string least = query.MinCount is > 1 and var minCount ? string.Create(Invariant, $"; {groups.Total:N0} with at least {minCount:N0} objects") : string.Empty;
        writer.WriteLine(string.Create(Invariant, $"They have {groups.Distinct:N0} {values}{least}.{Page(groups.Items.Count, groups.Total, groups.Skip, "group")}"));
        if (groups.Items.Count == 0)
        {
            return;
        }

        bool sum = query.Sum is not null;
        writer.WriteLine();
        writer.WriteLine($"| {string.Join(" | ", query.GroupBy.Select(Escape))} | Objects | Bytes |{(sum ? $" Sum of {Escape(query.Sum!)} |" : string.Empty)} One of them |");
        writer.WriteLine($"| {string.Join(" | ", query.GroupBy.Select(static _ => "---"))} | ---: | ---: |{(sum ? " ---: |" : string.Empty)} --- |");
        foreach (HeapQueryGroup group in groups.Items)
        {
            writer.WriteLine(string.Create(Invariant, $"| {string.Join(" | ", group.Keys.Select(Value))} | {group.Objects.Count:N0} | {group.Objects.Bytes:N0} |{(sum ? $" {group.Objects.Sum!.Text} |" : string.Empty)} {group.Example} |"));
        }
    }

    private static void WriteObjects(HeapQuery query, HeapQueryObjects objects, bool severalTypes, TextWriter writer)
    {
        IReadOnlyList<string> show = query.Show ?? [];
        bool liveness = query.From?.Liveness == Liveness.All;
        if (objects.Items.Count < objects.Total)
        {
            writer.WriteLine();
            writer.WriteLine(Page(objects.Items.Count, objects.Total, objects.Skip, "object").TrimStart());
        }

        writer.WriteLine();
        writer.WriteLine($"| Address |{(severalTypes ? " Type |" : string.Empty)}{string.Concat(show.Select(static s => $" {Escape(s)} |"))} Size |{(liveness ? " Live |" : string.Empty)}{(query.Holders ? " Held by |" : string.Empty)}");
        writer.WriteLine($"| --- |{(severalTypes ? " --- |" : string.Empty)}{string.Concat(show.Select(static _ => " --- |"))} ---: |{(liveness ? " --- |" : string.Empty)}{(query.Holders ? " --- |" : string.Empty)}");
        foreach (HeapQueryObject item in objects.Items)
        {
            string type = severalTypes ? $" {Escape(item.Type)} |" : string.Empty;
            string live = liveness ? (item.Live ? " yes |" : " no |") : string.Empty;
            string heldBy = query.Holders ? $" {string.Join(", ", (item.HeldBy ?? []).Select(Escape))} |" : string.Empty;
            writer.WriteLine(string.Create(Invariant, $"| {item.Address} |{type}{string.Concat(item.Values.Select(static v => $" {Value(v)} |"))} {item.Size:N0} |{live}{heldBy}"));
        }
    }

    private static string Total(HeapQuery query, HeapQueryTotal matched) => matched.Sum is { } sum
        ? string.Create(Invariant, $" Their {Escape(query.Sum!)} adds up to {sum.Text}{(matched.Summed < matched.Count ? $", over the {matched.Summed:N0} that have one" : string.Empty)}.")
        : string.Empty;

    private static string Page(int shown, long total, int skip, string noun) => shown == total ? string.Empty
        : string.Create(Invariant, $" Listed: {shown:N0} of the {total:N0} {noun}s, from {noun} {skip + 1:N0}.");

    internal static string Similar(IReadOnlyList<string>? types) => types is null ? string.Empty
        : $" {(types.Count == 1 ? "A type with a similar name" : "Types with similar names")}: {string.Join(", ", types.Select(Escape))}.";

    private static void WriteMore(int total, int shown, string what, TextWriter writer)
    {
        if (total > shown)
        {
            writer.WriteLine();
            writer.WriteLine(string.Create(Invariant, $"{total - shown:N0} more {what} are not listed."));
        }
    }

    /// <summary>A value as a report shows it: texts in quotes, an enum's value by its name.</summary>
    internal static string Value(HeapQueryValue value)
    {
        string text = value.Kind switch
        {
            QueryValueKind.Null => "null",
            QueryValueKind.Absent => "no such field",
            QueryValueKind.Unreadable => "not read",
            QueryValueKind.Text => value.Text is null ? string.Create(Invariant, $"text of {value.Length:N0} characters") : $"\"{Escape(value.Text)}\"{(value.Length is { } length ? string.Create(Invariant, $" (cut, {length:N0} characters)") : string.Empty)}",
            QueryValueKind.Struct => Escape(value.Type ?? "a struct"),
            QueryValueKind.Object => $"{value.Text} ({Escape(value.Type ?? HeapGraph.UnknownType)})",
            _ => Escape(value.Text!),
        };
        return value.Member is { } member ? $"{Escape(member)} ({text})"
            : value is { Type: { } box, Kind: not (QueryValueKind.Object or QueryValueKind.Struct) } ? $"{text} ({Escape(box)})"
            : text;
    }
}

/// <summary>Writes a field list as Markdown, for people: a table of what a query can read of a type's objects.</summary>
public static class MarkdownFieldListWriter
{
    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(FieldListReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# Fields of {Escape(report.Type)}{(report.Path is { } path ? $" at {Escape(path)}" : string.Empty)} in {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report is { Types: { } types, Fields: { } fields, ComputedValues: { } computed })
        {
            Write(report, types, fields, computed, writer);
        }

        writer.WriteLine();
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.");
    }

    private static void Write(FieldListReport report, IReadOnlyList<string> types, IReadOnlyList<QueryField> fields, IReadOnlyList<string> computed, TextWriter writer)
    {
        writer.WriteLine();
        if (types.Count == 0)
        {
            writer.WriteLine(report.Path is null ? $"No live object is of this type, and the dump does not describe it.{MarkdownHeapQueryWriter.Similar(report.SimilarTypes)}" : "None of the first objects of this type references an object there.");
            return;
        }

        if (types.Count > 1 || types[0] != report.Type)
        {
            writer.WriteLine($"{(report.Path is null ? "Types looked at" : "Types of the objects there")}: {string.Join(", ", types.Select(Escape))}.");
            writer.WriteLine();
        }

        if (fields.Count == 0)
        {
            writer.WriteLine("It has no fields.");
        }
        else
        {
            writer.WriteLine("| Field | Holds | Type | Declared by |");
            writer.WriteLine("| --- | --- | --- | --- |");
            foreach (QueryField field in fields)
            {
                string holds = field.Kinds.Count == 0 ? "null in the objects looked at" : string.Join(" or ", field.Kinds.Select(Words)) + (field.Nullable ? " or null" : string.Empty);
                string members = field.Members is { Count: > 0 } names ? $": {string.Join(", ", names.Select(Escape))}" : string.Empty;
                writer.WriteLine($"| {Escape(field.Name)} | {holds}{members} | {Escape(field.Type ?? string.Empty)} | {Escape(field.DeclaringType ?? string.Empty)} |");
            }
        }

        writer.WriteLine();
        writer.WriteLine($"Computed values: {string.Join(", ", computed)}. A field that holds an object has fields of its own: list them with --path.");
    }
}
