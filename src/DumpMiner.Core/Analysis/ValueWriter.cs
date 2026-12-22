// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Writes values of the heap as reports give them.</summary>
internal sealed class ValueWriter(ClrHeap heap, ObjectReader objects, int maxTextLength, bool withholdText)
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public HeapQueryValue Write(HeapValue value)
    {
        var known = new HeapQueryValue { Kind = KindOf(value.Form) };
        HeapQueryValue written = value.Form switch
        {
            ValueForm.Boolean => known with { Text = value.Bits != 0 ? "true" : "false" },
            ValueForm.Integer => known with { Text = value.Integer.ToString(Invariant), Member = Member(value) },
            ValueForm.Single => known with { Text = ((float)value.Double).ToString("R", Invariant) },
            ValueForm.Double => known with { Text = value.Double.ToString("R", Invariant) },
            ValueForm.Decimal => known with { Text = ValueKeys.Normal(value.Decimal).ToString(Invariant) },
            ValueForm.Character => known with { Text = ObjectReader.Character((char)value.Bits) },
            ValueForm.Text => Text(value),
            ValueForm.Guid => known with { Text = Guid(value).ToString("D") },
            ValueForm.DateTime => Time(value.Ticks, DateTime.MaxValue.Ticks, () => value.DateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", Invariant)),
            ValueForm.DateTimeOffset => Time(value.Ticks, DateTime.MaxValue.Ticks, () => WithOffset(value)),
            ValueForm.Date => Time(value.Ticks, DateOnly.MaxValue.DayNumber, () => DateOnly.FromDayNumber((int)value.Ticks).ToString("yyyy-MM-dd", Invariant)),
            ValueForm.TimeOfDay => Time(value.Ticks, TimeOnly.MaxValue.Ticks, () => new TimeOnly(value.Ticks).ToString("HH:mm:ss.FFFFFFF", Invariant)),
            ValueForm.Duration => known with { Text = new TimeSpan(value.Ticks).ToString("c", Invariant) },
            ValueForm.TypeName => known with { Text = value.Type!.DisplayName ?? HeapGraph.UnknownType },
            ValueForm.Object => known with { Text = Hex.Address(value.Address), Type = value.Type?.DisplayName ?? HeapGraph.UnknownType },
            ValueForm.Struct => known with { Type = value.Type?.DisplayName },
            _ => known,
        };
        return value.Boxed is { } box ? written with { Type = box.DisplayName } : written;
    }

    /// <summary>What a report calls a value of the form.</summary>
    public static QueryValueKind KindOf(ValueForm form) => form switch
    {
        ValueForm.Absent => QueryValueKind.Absent,
        ValueForm.Unreadable => QueryValueKind.Unreadable,
        ValueForm.Null => QueryValueKind.Null,
        ValueForm.Boolean => QueryValueKind.Boolean,
        ValueForm.Integer => QueryValueKind.Integer,
        ValueForm.Single or ValueForm.Double or ValueForm.Decimal => QueryValueKind.Number,
        ValueForm.Character => QueryValueKind.Character,
        ValueForm.Text => QueryValueKind.Text,
        ValueForm.Guid => QueryValueKind.Guid,
        ValueForm.DateTime or ValueForm.DateTimeOffset or ValueForm.Date or ValueForm.TimeOfDay => QueryValueKind.Time,
        ValueForm.Duration => QueryValueKind.Duration,
        ValueForm.TypeName => QueryValueKind.Type,
        ValueForm.Object => QueryValueKind.Object,
        _ => QueryValueKind.Struct,
    };

    private string? Member(HeapValue value) =>
        value.Type is { IsEnum: true } type ? objects.EnumOf(type)?.Members.GetValueOrDefault(value.Integer.ToString(Invariant)) : null;

    private HeapQueryValue Text(HeapValue value)
    {
        if (withholdText)
        {
            return new HeapQueryValue { Kind = QueryValueKind.Text, Length = (int)value.Bits };
        }

        StringText text = objects.Text(heap.GetObject(value.Address), maxTextLength);
        return text.Value is null
            ? new HeapQueryValue { Kind = QueryValueKind.Unreadable }
            : new HeapQueryValue { Kind = QueryValueKind.Text, Text = text.Value, Length = text.Truncated ? text.Length : null };
    }

    // Memory that is no time any more, as a struct that was overwritten, holds ticks no time has.
    private static HeapQueryValue Time(long ticks, long last, Func<string> write) =>
        ticks >= 0 && ticks <= last ? new() { Kind = QueryValueKind.Time, Text = write() } : new() { Kind = QueryValueKind.Unreadable };

    private static string WithOffset(HeapValue value)
    {
        long local = value.Ticks + value.Offset.Ticks;
        return Math.Abs(value.Offset.TotalHours) <= 14 && local >= 0 && local <= DateTime.MaxValue.Ticks
            ? new DateTimeOffset(local, value.Offset).ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", Invariant)
            : new DateTime(value.Ticks, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", Invariant);
    }

    private static Guid Guid(HeapValue value)
    {
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt128LittleEndian(bytes, value.Bits);
        return new Guid(bytes);
    }
}
