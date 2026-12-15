// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;

namespace DumpMiner.Native;

/// <summary>What the program headers of a loaded ELF module say about where its tables are in memory.</summary>
/// <param name="LoadBias">What the loader added to the module's addresses.</param>
/// <param name="EhFrameHeader">Address of <c>.eh_frame_hdr</c>; null when the module has none.</param>
/// <param name="Dynamic">Address and size of the dynamic section; null when the module has none.</param>
internal sealed record ElfHeaders(ulong LoadBias, ulong? EhFrameHeader, (ulong Address, ulong Size)? Dynamic)
{
    private const uint PtLoad = 1;
    private const uint PtDynamic = 2;
    private const uint PtGnuEhFrame = 0x6474E550;
    private const int EntrySize = 56;

    /// <summary>Reads the headers of a 64-bit little-endian ELF module; null when they cannot be read.</summary>
    public static ElfHeaders? TryRead(NativeModule module)
    {
        Span<byte> header = stackalloc byte[64];
        if (!module.TryRead(module.Base, header) || !header[..4].SequenceEqual("\u007fELF"u8) || header[4] != 2 || header[5] != 1)
        {
            return null;
        }

        ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(header[32..]);
        int entrySize = BinaryPrimitives.ReadUInt16LittleEndian(header[54..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header[56..]);
        if (entrySize < EntrySize || count is 0 or > 4096 || offset > (ulong)(module.End - module.Base))
        {
            return null;
        }

        byte[] table = new byte[entrySize * count];
        if (!module.TryRead(module.Base + offset, table))
        {
            return null;
        }

        ulong? lowest = null;
        ulong? ehFrame = null;
        (ulong, ulong)? dynamic = null;
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = table.AsSpan(i * entrySize, entrySize);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            ulong address = BinaryPrimitives.ReadUInt64LittleEndian(entry[16..]);
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(entry[40..]);
            switch (type)
            {
                case PtLoad:
                    lowest = Math.Min(lowest ?? ulong.MaxValue, address & ~0xFFFUL);
                    break;
                case PtGnuEhFrame:
                    ehFrame = address;
                    break;
                case PtDynamic:
                    dynamic = (address, size);
                    break;
            }
        }

        if (lowest is not { } first)
        {
            return null;
        }

        ulong bias = module.Base - first;
        return new ElfHeaders(bias, ehFrame + bias, dynamic is var (dynamicAddress, dynamicSize) ? (dynamicAddress + bias, dynamicSize) : null);
    }
}
