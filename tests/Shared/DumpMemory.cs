// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;

namespace DumpMiner.Tests;

/// <summary>
/// Changes the process's memory in a copy of a dump, for what no program can be made to hold. A Linux core has it in its
/// PT_LOAD segments; a Windows minidump in the ranges of its memory list (stream 5) or full memory list (stream 9).
/// </summary>
internal static class DumpMemory
{
    public static void Write(string path, ulong address, ulong value)
    {
        using FileStream file = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        Span<byte> header = stackalloc byte[64];
        file.ReadExactly(header);
        long? at = BinaryPrimitives.ReadUInt32LittleEndian(header) == 0x504d444d ? MinidumpOffset(file, header, address) : CoreOffset(file, header, address);
        if (at is null)
        {
            throw new InvalidOperationException($"The dump holds no memory at 0x{address:x}.");
        }

        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        file.Position = at.Value;
        file.Write(bytes);
    }

    private static long? CoreOffset(FileStream file, ReadOnlySpan<byte> header, ulong address)
    {
        ulong programHeaders = BinaryPrimitives.ReadUInt64LittleEndian(header[32..]);
        int entrySize = BinaryPrimitives.ReadUInt16LittleEndian(header[54..]);
        int entries = BinaryPrimitives.ReadUInt16LittleEndian(header[56..]);
        Span<byte> entry = stackalloc byte[56];
        for (int i = 0; i < entries; i++)
        {
            file.Position = (long)programHeaders + (i * entrySize);
            file.ReadExactly(entry);
            ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]);
            ulong start = BinaryPrimitives.ReadUInt64LittleEndian(entry[16..]);
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(entry[32..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(entry) == 1 && address >= start && address + sizeof(ulong) <= start + size)
            {
                return (long)(offset + (address - start));
            }
        }

        return null;
    }

    private static long? MinidumpOffset(FileStream file, ReadOnlySpan<byte> header, ulong address)
    {
        uint streams = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        uint directory = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        Span<byte> entry = stackalloc byte[16];
        for (uint i = 0; i < streams; i++)
        {
            file.Position = directory + (i * 12);
            file.ReadExactly(entry[..12]);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            uint rva = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            if (type == 9)
            {
                file.Position = rva;
                file.ReadExactly(entry);
                ulong ranges = BinaryPrimitives.ReadUInt64LittleEndian(entry);
                ulong data = BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]);
                for (ulong r = 0; r < ranges; r++)
                {
                    file.Position = (long)(rva + 16 + (r * 16));
                    file.ReadExactly(entry);
                    ulong start = BinaryPrimitives.ReadUInt64LittleEndian(entry);
                    ulong size = BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]);
                    if (address >= start && address + sizeof(ulong) <= start + size)
                    {
                        return (long)(data + (address - start));
                    }

                    data += size;
                }
            }
            else if (type == 5)
            {
                file.Position = rva;
                file.ReadExactly(entry[..4]);
                uint ranges = BinaryPrimitives.ReadUInt32LittleEndian(entry);
                for (uint r = 0; r < ranges; r++)
                {
                    file.Position = rva + 4 + (r * 16);
                    file.ReadExactly(entry);
                    ulong start = BinaryPrimitives.ReadUInt64LittleEndian(entry);
                    uint size = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
                    if (address >= start && address + sizeof(ulong) <= start + size)
                    {
                        return BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]) + (long)(address - start);
                    }
                }
            }
        }

        return null;
    }
}
