// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>What the dump shows an expression holds.</summary>
/// <param name="Kind">How to read the rest.</param>
/// <param name="Bits">The object's address (0 for null), the number, or the address of the struct.</param>
/// <param name="Type">The type of the struct; null when it is not known.</param>
/// <param name="IsStale">Whether the struct has old addresses of the objects it refers to (<see cref="StaleObjects"/>).</param>
internal readonly record struct DumpValue(DumpValueKind Kind, ulong Bits, ClrType? Type = null, bool IsStale = false)
{
    public static DumpValue Unknown => default;

    public static DumpValue Null => new(DumpValueKind.Reference, 0);

    /// <summary>An object that is not null, whose address is not known.</summary>
    public static DumpValue Something => new(DumpValueKind.Something, 0);

    public static DumpValue Number(long value) => new(DumpValueKind.Number, unchecked((ulong)value));

    public static DumpValue Reference(ulong address) => new(DumpValueKind.Reference, address);

    public long AsNumber => unchecked((long)Bits);

    /// <summary>The address of the object it refers to; null for anything but a reference to one.</summary>
    public ulong? Object => Kind == DumpValueKind.Reference && Bits != 0 ? Bits : null;

    /// <summary>
    /// Whether the value is missing: a null reference, a <c>T?</c> without a value or, when <paramref name="zero"/>, a number
    /// that is 0. Null when the dump does not show it.
    /// </summary>
    public bool? IsMissing(IDataReader memory, bool zero)
    {
        switch (Kind)
        {
            case DumpValueKind.Something:
                return false;
            case DumpValueKind.Reference:
                return Bits == 0;
            case DumpValueKind.Number:
                return zero ? Bits == 0 : null;
            case DumpValueKind.Struct when zero:
                // A decimal is 0 when its 96-bit number is; the sign and the scale come first.
                Span<byte> number = stackalloc byte[16];
                return Type?.Name == "System.Decimal" && memory.Read(Bits, number) == number.Length
                    ? BinaryPrimitives.ReadUInt32LittleEndian(number[4..]) == 0 && BinaryPrimitives.ReadUInt64LittleEndian(number[8..]) == 0
                    : null;
            case DumpValueKind.Struct:
                // The first field of T? says whether it has a value.
                Span<byte> hasValue = stackalloc byte[1];
                return memory.Read(Bits, hasValue) == 1 ? hasValue[0] == 0 : null;
            default:
                return null;
        }
    }
}

internal enum DumpValueKind
{
    /// <summary>The dump does not show it.</summary>
    Unknown,

    /// <summary>A reference to an object, or null.</summary>
    Reference,

    /// <summary>A reference to an object that is not named by its address.</summary>
    Something,

    Number,

    /// <summary>A struct at an address.</summary>
    Struct,
}
