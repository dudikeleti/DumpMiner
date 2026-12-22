// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// A value, or several, in 24 bytes, so that equal keys mean values a report writes the same: the bits of a number, or
/// 128 bits of the SHA-256 of a text or of several values, with what they are of.
/// </summary>
/// <param name="Bits">The value's bits, normalised, or its hash.</param>
/// <param name="Tag">The value's form in the lowest 8 bits, and the method table of the box it was in above them.</param>
internal readonly record struct ValueKey(UInt128 Bits, ulong Tag);

/// <summary>Makes <see cref="ValueKey"/>s of values.</summary>
internal sealed class ValueKeys(IMemoryReader memory) : IDisposable
{
    private const ulong Several = 0xFF;

    private readonly Dictionary<string, ulong> _typesByName = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, ulong> _types = [];

    public HeapText Text { get; } = new(memory);

    /// <summary>The key of a value; null when the text of a string cannot be read.</summary>
    public ValueKey? Of(HeapValue value)
    {
        UInt128 bits;
        switch (value.Form)
        {
            case ValueForm.Text:
                if (Text.Hash(value.Address, (int)value.Bits) is not { } hash)
                {
                    return null;
                }

                bits = hash;
                break;
            case ValueForm.Single:
                float single = (float)value.Double;
                bits = float.IsNaN(single) ? BitConverter.SingleToUInt32Bits(float.NaN) : single == 0 ? 0 : (uint)value.Bits;
                break;
            case ValueForm.Double:
                bits = double.IsNaN(value.Double) ? BitConverter.DoubleToUInt64Bits(double.NaN) : value.Double == 0 ? 0 : (ulong)value.Bits;
                break;
            case ValueForm.Decimal:
                Span<int> parts = stackalloc int[4];
                decimal.GetBits(Normal(value.Decimal), parts);
                bits = MemoryMarshal.Read<UInt128>(MemoryMarshal.AsBytes(parts));
                break;
            case ValueForm.DateTime:
                // Local time has two kinds, the second for the hour a clock goes through twice.
                bits = (ulong)value.Ticks | ((ulong)Math.Min((uint)((ulong)value.Bits >> 62), 2u) << 62);
                break;
            case ValueForm.Object:
                bits = value.Address;
                break;
            case ValueForm.TypeName:
                bits = SameName(value.Type!);
                break;
            default:
                bits = value.Bits;
                break;
        }

        return new ValueKey(bits, ((value.Boxed?.MethodTable ?? 0) << 8) | (ulong)value.Form);
    }

    /// <summary>One key for several values, in their order.</summary>
    public static ValueKey Of(ReadOnlySpan<ValueKey> keys)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(MemoryMarshal.AsBytes(keys), digest);
        return new ValueKey(MemoryMarshal.Read<UInt128>(digest), Several);
    }

    /// <summary>The number without zeros at its end, as 12.50 and 12.5 are one number.</summary>
    public static decimal Normal(decimal value) => value == 0 ? 0 : value / 1.0000000000000000000000000000m;

    public void Dispose() => Text.Dispose();

    // Types of the same name, one per load context or application domain, are one type to a report.
    private ulong SameName(ClrType type)
    {
        if (!_types.TryGetValue(type.MethodTable, out ulong first))
        {
            string name = type.DisplayName ?? HeapGraph.UnknownType;
            if (!_typesByName.TryGetValue(name, out first))
            {
                _typesByName.Add(name, first = type.MethodTable);
            }

            _types.Add(type.MethodTable, first);
        }

        return first;
    }
}
