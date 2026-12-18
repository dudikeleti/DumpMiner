// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;

namespace DumpMiner.Native;

/// <summary>The data directories of a loaded 64-bit PE module that unwinding and naming read.</summary>
/// <param name="Exports">Relative address and size of the export directory; null when the module exports nothing.</param>
/// <param name="Exceptions">Relative address and size of the function table (<c>.pdata</c>); null when it has none.</param>
/// <param name="Cor">Relative address and size of the CLI header of a managed module; null for a native module.</param>
/// <param name="Debug">Relative address and size of the debug directory; null when the module has none.</param>
/// <param name="Sections">The relative address of each section, in the order of the section table.</param>
internal sealed record PeHeaders((uint Rva, uint Size)? Exports, (uint Rva, uint Size)? Exceptions, (uint Rva, uint Size)? Cor, (uint Rva, uint Size)? Debug, IReadOnlyList<uint> Sections)
{
    private const uint CodeView = 2;

    private const ushort Pe32Plus = 0x20B;

    /// <summary>Reads the headers of a PE32+ module from its memory; null when they cannot be read or it is not PE32+.</summary>
    public static PeHeaders? TryRead(NativeModule module)
    {
        Span<byte> dos = stackalloc byte[64];
        if (!module.TryRead(module.Base, dos) || !dos[..2].SequenceEqual("MZ"u8))
        {
            return null;
        }

        uint peOffset = BinaryPrimitives.ReadUInt32LittleEndian(dos[0x3C..]);
        Span<byte> headers = stackalloc byte[24 + 240];
        if (peOffset > 0x10000 || !module.TryRead(module.Base + peOffset, headers) || !headers[..4].SequenceEqual("PE\0\0"u8))
        {
            return null;
        }

        Span<byte> optional = headers[24..];
        if (BinaryPrimitives.ReadUInt16LittleEndian(optional) != Pe32Plus)
        {
            return null;
        }

        uint count = BinaryPrimitives.ReadUInt32LittleEndian(optional[108..]);
        int sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(headers[6..]);
        int optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(headers[20..]);
        byte[] sectionTable = new byte[sectionCount * 40];
        uint[] sections = module.TryRead(module.Base + peOffset + 24 + (uint)optionalSize, sectionTable)
            ? [.. Enumerable.Range(0, sectionCount).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(sectionTable.AsSpan((i * 40) + 12)))]
            : [];
        return new PeHeaders(Directory(optional, count, 0), Directory(optional, count, 3), Directory(optional, count, 14), Directory(optional, count, 6), sections);
    }

    /// <summary>
    /// The PDB the module's debug directory names: the file name its linker wrote, the GUID and the age that identify
    /// its build; null when the module names none, or the record cannot be read.
    /// </summary>
    public (string Path, Guid Id, uint Age)? CodeViewPdb(NativeModule module)
    {
        if (Debug is not var (rva, size) || size is 0 or > 28 * 64)
        {
            return null;
        }

        byte[] entries = new byte[size - (size % 28)];
        if (!module.TryRead(module.Base + rva, entries))
        {
            return null;
        }

        for (int i = 0; i + 28 <= entries.Length; i += 28)
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(i + 12));
            uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(i + 16));
            uint dataRva = BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(i + 20));
            if (type != CodeView || dataSize is < 25 or > 24 + 1024 || dataRva == 0)
            {
                continue;
            }

            byte[] record = new byte[dataSize];
            if (!module.TryRead(module.Base + dataRva, record) || !record.AsSpan(0, 4).SequenceEqual("RSDS"u8))
            {
                continue;
            }

            int end = Array.IndexOf(record, (byte)0, 24);
            string path = System.Text.Encoding.UTF8.GetString(record, 24, (end < 0 ? record.Length : end) - 24);
            return path.Length == 0 ? null : (path, new Guid(record.AsSpan(4, 16)), BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(20)));
        }

        return null;
    }

    private static (uint, uint)? Directory(ReadOnlySpan<byte> optional, uint count, int index)
    {
        if (index >= count)
        {
            return null;
        }

        ReadOnlySpan<byte> entry = optional.Slice(112 + (index * 8), 8);
        uint rva = BinaryPrimitives.ReadUInt32LittleEndian(entry);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
        return rva == 0 || size == 0 ? null : (rva, size);
    }
}
