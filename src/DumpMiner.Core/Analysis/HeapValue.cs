// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>What a <see cref="HeapValue"/> holds, and so how its bits compare.</summary>
internal enum ValueForm : byte
{
    /// <summary>The object's type has no such value.</summary>
    Absent,

    /// <summary>The dump lacks the memory, or does not describe the field's type.</summary>
    Unreadable,

    Null,
    Boolean,

    /// <summary>A whole number of any size and sign, or an enum's.</summary>
    Integer,
    Single,
    Double,
    Decimal,
    Character,

    /// <summary>A string, by where it is: its characters are read when they are compared.</summary>
    Text,
    Guid,
    DateTime,
    DateTimeOffset,
    Date,
    TimeOfDay,
    Duration,
    TypeName,

    /// <summary>An object, by its address.</summary>
    Object,

    /// <summary>A struct held inline whose fields have names of their own.</summary>
    Struct,
}

/// <summary>A value a query reads from an object of the heap.</summary>
/// <param name="Form">What it holds.</param>
/// <param name="Bits">
/// The value: a whole number in two's complement, the bits of a floating-point or decimal number or a GUID, ticks, days,
/// a string's length, or a type's method table. A <c>DateTime</c> keeps its kind in the top two bits, as in memory, and a
/// <c>DateTimeOffset</c> its offset in minutes above its 64 bits of UTC ticks.
/// </param>
/// <param name="Address">Where the string or object is; 0 for other values.</param>
/// <param name="Type">The enum of a whole number, the type a <see cref="ValueForm.TypeName"/> names, or the object's type.</param>
/// <param name="Boxed">The type of the box the value was in; null for a value that was in none.</param>
internal readonly record struct HeapValue(ValueForm Form, UInt128 Bits = default, ulong Address = 0, ClrType? Type = null, ClrType? Boxed = null)
{
    private const ulong TicksMask = 0x3FFF_FFFF_FFFF_FFFF;

    public static HeapValue Absent => default;

    public static HeapValue Unreadable => new(ValueForm.Unreadable);

    public static HeapValue Null => new(ValueForm.Null);

    public static HeapValue Of(long number) => new(ValueForm.Integer, (UInt128)(Int128)number);

    public static HeapValue Of(bool value) => new(ValueForm.Boolean, value ? 1u : 0u);

    public bool IsNumber => Form is ValueForm.Integer or ValueForm.Single or ValueForm.Double or ValueForm.Decimal;

    public Int128 Integer => (Int128)Bits;

    public double Double => Form == ValueForm.Single ? BitConverter.UInt32BitsToSingle((uint)Bits) : BitConverter.UInt64BitsToDouble((ulong)Bits);

    public decimal Decimal => new([(int)(uint)Bits, (int)(uint)(Bits >> 32), (int)(uint)(Bits >> 64), (int)(uint)(Bits >> 96)]);

    /// <summary>The ticks or days of a time or duration, without a time's kind or offset.</summary>
    public long Ticks => (long)(Form == ValueForm.DateTime ? (ulong)Bits & TicksMask : (ulong)Bits);

    public DateTime DateTime => new(Ticks, ((ulong)Bits >> 62) switch { 0 => DateTimeKind.Unspecified, 1 => DateTimeKind.Utc, _ => DateTimeKind.Local });

    public TimeSpan Offset => TimeSpan.FromMinutes((short)(ushort)(Bits >> 64));

    /// <summary>The number as a double, for a total; 0 for a null.</summary>
    public double ToDouble() => Form switch
    {
        ValueForm.Integer => (double)Integer,
        ValueForm.Decimal => (double)Decimal,
        ValueForm.Single or ValueForm.Double => Double,
        _ => 0,
    };

    /// <summary>
    /// The value as 64 bits that are larger for a larger value of the same form, for ordering; null for a value that has
    /// no order. Whole numbers above 64 signed bits and decimals of more digits than a double keeps can come out equal.
    /// </summary>
    public ulong? ToOrder() => Form switch
    {
        ValueForm.Integer => Integer > long.MaxValue ? ulong.MaxValue : (ulong)(long)Integer ^ (1UL << 63),
        ValueForm.Boolean or ValueForm.Character or ValueForm.Date or ValueForm.TimeOfDay => (ulong)Bits,
        ValueForm.DateTime or ValueForm.DateTimeOffset => (ulong)Ticks,
        ValueForm.Duration => (ulong)Ticks ^ (1UL << 63),
        ValueForm.Single or ValueForm.Double or ValueForm.Decimal when !double.IsNaN(ToDouble()) => Order(ToDouble()),
        _ => null,
    };

    // The bits of a double order as whole numbers do once negative ones are turned over; -0 is 0.
    internal static ulong Order(double value)
    {
        long bits = BitConverter.DoubleToInt64Bits(value == 0 ? 0 : value);
        return bits < 0 ? ~(ulong)bits : (ulong)bits | (1UL << 63);
    }
}
