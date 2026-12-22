// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Writes values of the heap as reports give them.</summary>
internal sealed class ValueWriter(ClrHeap heap, ObjectReader objects, int maxTextLength)
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public HeapQueryValue Write(HeapValue value)
    {
        HeapQueryValue written = value.Form switch
        {
            ValueForm.Absent => new() { Kind = QueryValueKind.Absent },
            ValueForm.Unreadable => new() { Kind = QueryValueKind.Unreadable },
            ValueForm.Null => new() { Kind = QueryValueKind.Null },
            ValueForm.Boolean => new() { Kind = QueryValueKind.Boolean, Text = value.Bits != 0 ? "true" : "false" },
            ValueForm.Integer => Integer(value),
            ValueForm.Single => new() { Kind = QueryValueKind.Number, Text = ((float)value.Double).ToString("R", Invariant) },
            ValueForm.Double => new() { Kind = QueryValueKind.Number, Text = value.Double.ToString("R", Invariant) },
            ValueForm.Decimal => new() { Kind = QueryValueKind.Number, Text = ValueKeys.Normal(value.Decimal).ToString(Invariant) },
            ValueForm.Character => new() { Kind = QueryValueKind.Character, Text = ObjectReader.Character((char)value.Bits) },
            ValueForm.Text => Text(value),
            ValueForm.Guid => new() { Kind = QueryValueKind.Guid, Text = Guid(value).ToString("D") },
            ValueForm.DateTime => Time(value.Ticks, DateTime.MaxValue.Ticks, () => value.DateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", Invariant)),
            ValueForm.DateTimeOffset => Time(value.Ticks, DateTime.MaxValue.Ticks, () => WithOffset(value)),
            ValueForm.Date => Time(value.Ticks, DateOnly.MaxValue.DayNumber, () => DateOnly.FromDayNumber((int)value.Ticks).ToString("yyyy-MM-dd", Invariant)),
            ValueForm.TimeOfDay => Time(value.Ticks, TimeOnly.MaxValue.Ticks, () => new TimeOnly(value.Ticks).ToString("HH:mm:ss.FFFFFFF", Invariant)),
            ValueForm.Duration => new() { Kind = QueryValueKind.Duration, Text = new TimeSpan(value.Ticks).ToString("c", Invariant) },
            ValueForm.TypeName => new() { Kind = QueryValueKind.Type, Text = value.Type!.DisplayName ?? HeapGraph.UnknownType },
            ValueForm.Object => new() { Kind = QueryValueKind.Object, Text = Hex.Address(value.Address), Type = value.Type?.DisplayName ?? HeapGraph.UnknownType },
            _ => new() { Kind = QueryValueKind.Struct, Type = value.Type?.DisplayName },
        };
        return value.Boxed is { } box ? written with { Type = box.DisplayName } : written;
    }

    private HeapQueryValue Integer(HeapValue value)
    {
        string text = value.Integer.ToString(Invariant);
        return new HeapQueryValue
        {
            Kind = QueryValueKind.Integer,
            Text = text,
            Member = value.Type is { IsEnum: true } type ? objects.EnumOf(type)?.Members.GetValueOrDefault(text) : null,
        };
    }

    private HeapQueryValue Text(HeapValue value)
    {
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
