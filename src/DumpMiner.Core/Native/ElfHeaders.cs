// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Memory;

namespace DumpMiner.Native;

/// <summary>What the program headers of a loaded ELF module say about its memory, and where its tables are in it.</summary>
/// <param name="LoadBias">What the loader added to the module's addresses.</param>
/// <param name="EhFrameHeader">Address of <c>.eh_frame_hdr</c>; null when the module has none.</param>
/// <param name="Dynamic">Address and size of the dynamic section; null when the module has none.</param>
/// <param name="Segments">The pages the loader maps, by the module's own addresses, with what code may do with them. Where two hold a page, the later one counts.</param>
internal sealed record ElfHeaders(ulong LoadBias, ulong? EhFrameHeader, (ulong Address, ulong Size)? Dynamic, IReadOnlyList<(AddressRange Pages, RegionProtection Protection)> Segments)
{
    private const ulong PageMask = ~0xFFFUL;
    private const uint PtLoad = 1;
    private const uint PtDynamic = 2;
    private const uint PtGnuEhFrame = 0x6474E550;
    private const uint PtGnuRelro = 0x6474E552;
    private const int EntrySize = 56;

    /// <summary>What code may do with the module's memory at <paramref name="address"/>, unless the program changed it; null where the loader maps none of the module.</summary>
    public RegionProtection? ProtectionAt(ulong address)
    {
        for (int i = Segments.Count - 1; i >= 0; i--)
        {
            if (Segments[i].Pages.Contains(address - LoadBias))
            {
                return Segments[i].Protection;
            }
        }

        return null;
    }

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
        List<(AddressRange Pages, RegionProtection Protection)> segments = [];
        AddressRange? sealedPages = null;
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = table.AsSpan(i * entrySize, entrySize);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            ulong address = BinaryPrimitives.ReadUInt64LittleEndian(entry[16..]);
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(entry[40..]);
            switch (type)
            {
                case PtLoad:
                    lowest = Math.Min(lowest ?? ulong.MaxValue, address & PageMask);
                    segments.Add((new(address & PageMask, (address + size + ~PageMask) & PageMask), DumpMemoryMap.ElfProtection(BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]))));
                    break;
                case PtGnuRelro:
                    sealedPages = new(address & PageMask, (address + size) & PageMask);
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

        // The loader takes the right to write these pages away once it has written the addresses in them.
        if (sealedPages is { } relocated)
        {
            segments.Add((relocated, RegionProtection.Read));
        }

        ulong bias = module.Base - first;
        return new ElfHeaders(bias, ehFrame + bias, dynamic is var (dynamicAddress, dynamicSize) ? (dynamicAddress + bias, dynamicSize) : null, segments);
    }
}
