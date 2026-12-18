// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;

namespace DumpMiner.Dumps;

/// <summary>Reads process memory; returns the number of bytes read, which is less than requested where memory is missing.</summary>
internal delegate int ReadMemory(ulong address, Span<byte> buffer);

/// <summary>Little-endian values read through a <see cref="ReadMemory"/>; null where the memory is missing.</summary>
internal static class ReadMemoryValues
{
    public static uint? UInt32(this ReadMemory read, ulong address)
    {
        Span<byte> value = stackalloc byte[sizeof(uint)];
        return read(address, value) == value.Length ? BinaryPrimitives.ReadUInt32LittleEndian(value) : null;
    }

    public static ulong? UInt64(this ReadMemory read, ulong address)
    {
        Span<byte> value = stackalloc byte[sizeof(ulong)];
        return read(address, value) == value.Length ? BinaryPrimitives.ReadUInt64LittleEndian(value) : null;
    }
}
