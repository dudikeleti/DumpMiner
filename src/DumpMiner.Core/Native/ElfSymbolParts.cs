// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Symbols;

namespace DumpMiner.Native;

/// <summary>
/// Copies from an ELF debug file only what names its functions: the build ID note, the full symbol table with its
/// strings, and the section names. The .NET runtime's debug file is mostly DWARF (about 130 MB for libcoreclr.so),
/// while its symbol table and strings take about 2 MB, so only those parts are read from a symbol server. The copy
/// keeps every section header at its index, so that symbols and links still refer to the right sections; a section
/// left out keeps its address and size but has no bytes in the file, as in a stripped file.
/// </summary>
internal static class ElfSymbolParts
{
    private const int HeaderSize = 64;
    private const int SectionEntrySize = 64;
    private const uint ShtSymtab = 2;
    private const uint ShtNote = 7;
    private const uint ShtNobits = 8;
    private const int MaxSections = 1 << 16;
    private const ulong MaxNoteBytes = 1 << 16;

    /// <summary>Writes to <paramref name="destination"/> an ELF file with the parts of the file that <paramref name="read"/> reads that name its functions.</summary>
    /// <exception cref="InvalidDataException">The file is not a 64-bit little-endian ELF file with a symbol table.</exception>
    public static void Write(SymbolFileRange read, Stream destination)
    {
        byte[] header = read(0, HeaderSize);
        if (!header.AsSpan(0, 4).SequenceEqual("\u007fELF"u8) || header[4] != 2 || header[5] != 1)
        {
            throw new InvalidDataException("it is not a 64-bit little-endian ELF file.");
        }

        long sectionsOffset = checked((long)BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(0x28)));
        int entrySize = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0x3A));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0x3C));
        int namesIndex = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0x3E));
        if (sectionsOffset == 0 || entrySize < SectionEntrySize)
        {
            throw new InvalidDataException("it has no section headers.");
        }

        // With 0xFF00 sections or more, the first section header holds the count and the section names' index.
        if (count == 0 || namesIndex == 0xFFFF)
        {
            byte[] first = read(sectionsOffset, SectionEntrySize);
            count = count == 0 ? (int)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(first.AsSpan(32)), MaxSections + 1UL) : count;
            namesIndex = namesIndex == 0xFFFF ? (int)BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(40)) : namesIndex;
        }

        if (count is 0 or > MaxSections)
        {
            throw new InvalidDataException($"it records {count} sections.");
        }

        byte[] table = read(sectionsOffset, entrySize * count);
        byte[] sections = new byte[SectionEntrySize * count];
        bool[] keep = new bool[count];
        bool hasSymbols = false;
        for (int index = 0; index < count; index++)
        {
            Span<byte> section = sections.AsSpan(index * SectionEntrySize, SectionEntrySize);
            table.AsSpan(index * entrySize, SectionEntrySize).CopyTo(section);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(section[4..]);
            uint link = BinaryPrimitives.ReadUInt32LittleEndian(section[40..]);
            if (type == ShtSymtab && link < count)
            {
                keep[index] = keep[link] = hasSymbols = true;
            }
            else if (type == ShtNote && BinaryPrimitives.ReadUInt64LittleEndian(section[32..]) <= MaxNoteBytes)
            {
                keep[index] = true;
            }
        }

        if (!hasSymbols)
        {
            throw new InvalidDataException("it has no symbol table.");
        }

        if (namesIndex < count)
        {
            keep[namesIndex] = true;
        }

        long offset = HeaderSize;
        var parts = new List<(long Offset, byte[] Bytes)>();
        for (int index = 1; index < count; index++)
        {
            Span<byte> section = sections.AsSpan(index * SectionEntrySize, SectionEntrySize);
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(section[32..]);
            if (keep[index] && Type(sections, index) != ShtNobits && size > 0)
            {
                offset = Align(offset);
                parts.Add((offset, read(checked((long)BinaryPrimitives.ReadUInt64LittleEndian(section[24..])), checked((int)size))));
                BinaryPrimitives.WriteUInt64LittleEndian(section[24..], (ulong)offset);
                offset += (long)size;
            }
            else if (Type(sections, index) != 0)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(section[4..], ShtNobits);
                BinaryPrimitives.WriteUInt64LittleEndian(section[24..], 0);
            }
        }

        long tableOffset = Align(offset);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(0x20), 0); // No program headers.
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(0x28), (ulong)tableOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x36), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x38), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x3A), SectionEntrySize);

        destination.Write(header);
        long written = HeaderSize;
        foreach ((long at, byte[] bytes) in parts)
        {
            Pad(destination, at - written);
            destination.Write(bytes);
            written = at + bytes.Length;
        }

        Pad(destination, tableOffset - written);
        destination.Write(sections);
    }

    private static uint Type(byte[] sections, int index) => BinaryPrimitives.ReadUInt32LittleEndian(sections.AsSpan(index * SectionEntrySize + 4));

    private static long Align(long offset) => (offset + 7) & ~7L;

    private static void Pad(Stream destination, long count)
    {
        for (; count > 0; count--)
        {
            destination.WriteByte(0);
        }
    }
}
