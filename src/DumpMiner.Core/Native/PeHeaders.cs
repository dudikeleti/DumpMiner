// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;

namespace DumpMiner.Native;

/// <summary>The data directories of a loaded 64-bit PE module that unwinding and naming read.</summary>
/// <param name="Exports">Relative address and size of the export directory; null when the module exports nothing.</param>
/// <param name="Exceptions">Relative address and size of the function table (<c>.pdata</c>); null when it has none.</param>
/// <param name="Cor">Relative address and size of the CLI header of a managed module; null for a native module.</param>
internal sealed record PeHeaders((uint Rva, uint Size)? Exports, (uint Rva, uint Size)? Exceptions, (uint Rva, uint Size)? Cor)
{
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
        return new PeHeaders(Directory(optional, count, 0), Directory(optional, count, 3), Directory(optional, count, 14));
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
