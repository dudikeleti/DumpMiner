// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Native;

/// <summary>
/// What an ELF file's section headers say about its symbols: the functions of its full symbol table (<c>.symtab</c>),
/// which unlike the dynamic one also names the functions the module does not export, its GNU build ID, and the
/// separate debug file its <c>.gnu_debuglink</c> section names. A module's file usually loses its symbol table when it
/// is stripped for release; the table then lives in that debug file.
/// </summary>
/// <param name="BuildId">The GNU build ID, as upper-case hex; null when the file records none.</param>
/// <param name="DebugLink">The file name and CRC-32 of the separate debug file; null when the file names none.</param>
/// <param name="Functions">The functions of the full symbol table, at their link-time addresses; empty when it has none.</param>
internal sealed record ElfSymbolFile(string? BuildId, (string Name, uint Crc)? DebugLink, IReadOnlyList<(ulong Address, ulong Size, string Name)> Functions)
{
    private const uint ShtSymtab = 2;
    private const uint ShtNote = 7;
    private const uint ShtNobits = 8;
    private const int SectionEntrySize = 64;
    private const int SymbolSize = 24;
    private const int MaxSections = 1 << 16;
    private const long MaxSymbolBytes = 1L << 28;
    private const long MaxStringBytes = 1L << 28;
    private const int MaxNameLength = 4096;

    /// <summary>Reads the section headers of the 64-bit little-endian ELF file at <paramref name="path"/>; null when it is not one, or cannot be read.</summary>
    public static ElfSymbolFile? TryRead(string path)
    {
        try
        {
            using SafeFileHandle file = File.OpenHandle(path);
            return Read(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static ElfSymbolFile? Read(SafeFileHandle file)
    {
        long length = RandomAccess.GetLength(file);
        byte[] header = new byte[64];
        if (RandomAccess.Read(file, header, 0) < 64 || !header.AsSpan(0, 4).SequenceEqual("\u007fELF"u8) || header[4] != 2 || header[5] != 1)
        {
            return null;
        }

        ulong sectionsOffset = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(0x28));
        int entrySize = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0x3A));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0x3C));
        int namesIndex = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0x3E));
        if (sectionsOffset == 0 || sectionsOffset >= (ulong)length || entrySize < SectionEntrySize)
        {
            return null;
        }

        // With 0xFF00 sections or more, the first section header holds the count and the section names' index.
        if (count == 0 || namesIndex == 0xFFFF)
        {
            byte[] first = new byte[SectionEntrySize];
            if (RandomAccess.Read(file, first, (long)sectionsOffset) < SectionEntrySize)
            {
                return null;
            }

            count = count == 0 ? (int)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(first.AsSpan(32)), MaxSections + 1UL) : count;
            namesIndex = namesIndex == 0xFFFF ? (int)BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(40)) : namesIndex;
        }

        if (count is 0 or > MaxSections || (ulong)entrySize * (ulong)count > (ulong)length - sectionsOffset)
        {
            return null;
        }

        byte[] table = new byte[entrySize * count];
        if (RandomAccess.Read(file, table, (long)sectionsOffset) < table.Length)
        {
            return null;
        }

        Section[] sections = [.. Enumerable.Range(0, count).Select(i => Section.Read(table.AsSpan(i * entrySize, SectionEntrySize)))];
        byte[] sectionNames = namesIndex < count ? ReadSection(file, length, sections[namesIndex], MaxStringBytes) ?? [] : [];

        string? buildId = null;
        (string, uint)? debugLink = null;
        List<(ulong, ulong, string)> functions = [];
        foreach (Section section in sections)
        {
            string name = CString(sectionNames, section.Name) ?? string.Empty;
            if (section.Type == ShtNote && buildId is null && section.Size <= 1 << 16 && ReadSection(file, length, section, 1 << 16) is { } notes)
            {
                buildId = GnuBuildId(notes);
            }
            else if (name == ".gnu_debuglink" && section.Size <= MaxNameLength + 8 && ReadSection(file, length, section, MaxNameLength + 8) is { } link)
            {
                debugLink = DebugLinkOf(link);
            }
            else if (section.Type == ShtSymtab && functions.Count == 0 && section.Link < count)
            {
                ReadFunctions(file, length, section, sections[(int)section.Link], functions);
            }
        }

        return new ElfSymbolFile(buildId, debugLink, functions);
    }

    private static void ReadFunctions(SafeFileHandle file, long length, Section symbols, Section strings, List<(ulong, ulong, string)> functions)
    {
        if (ReadSection(file, length, symbols, MaxSymbolBytes) is not { } table || ReadSection(file, length, strings, MaxStringBytes) is not { } names)
        {
            return;
        }

        for (int offset = 0; offset + SymbolSize <= table.Length; offset += SymbolSize)
        {
            ReadOnlySpan<byte> symbol = table.AsSpan(offset, SymbolSize);
            int type = symbol[4] & 0xF;
            ushort section = BinaryPrimitives.ReadUInt16LittleEndian(symbol[6..]);
            ulong value = BinaryPrimitives.ReadUInt64LittleEndian(symbol[8..]);
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(symbol[16..]);
            // Defined functions (and GNU indirect functions) of any binding: local ones are the ones exports lack.
            // Section indexes from 0xFF00 are reserved: absolute and common symbols, which are no code.
            if (type is not (2 or 10) || section is 0 or >= 0xFF00 || size == 0
                || CString(names, BinaryPrimitives.ReadUInt32LittleEndian(symbol)) is not { Length: > 0 } name)
            {
                continue;
            }

            functions.Add((value, size, name));
        }
    }

    private static byte[]? ReadSection(SafeFileHandle file, long length, Section section, long max)
    {
        if (section.Type == ShtNobits || section.Size == 0 || section.Size > (ulong)max || section.Offset > (ulong)length || section.Size > (ulong)length - section.Offset)
        {
            return null;
        }

        byte[] bytes = new byte[section.Size];
        return RandomAccess.Read(file, bytes, (long)section.Offset) == bytes.Length ? bytes : null;
    }

    private static string? CString(byte[] strings, uint offset)
    {
        if (offset >= strings.Length)
        {
            return null;
        }

        ReadOnlySpan<byte> rest = strings.AsSpan((int)offset);
        int end = rest.IndexOf((byte)0);
        return end is < 0 or > MaxNameLength ? null : Encoding.UTF8.GetString(rest[..end]);
    }

    private static string? GnuBuildId(ReadOnlySpan<byte> notes)
    {
        while (notes.Length >= 12)
        {
            uint nameSize = BinaryPrimitives.ReadUInt32LittleEndian(notes);
            uint descSize = BinaryPrimitives.ReadUInt32LittleEndian(notes[4..]);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(notes[8..]);
            ulong descStart = 12 + Align4(nameSize);
            ulong next = descStart + Align4(descSize);
            if (next > (ulong)notes.Length)
            {
                return null;
            }

            if (type == 3 && nameSize == 4 && notes.Slice(12, 4).SequenceEqual("GNU\0"u8) && descSize > 0)
            {
                return Convert.ToHexString(notes.Slice((int)descStart, (int)descSize));
            }

            notes = notes[(int)next..];
        }

        return null;
    }

    // The section holds the file name, ended by a zero and padded to four bytes, then the file's CRC-32.
    private static (string, uint)? DebugLinkOf(byte[] link)
    {
        int end = Array.IndexOf(link, (byte)0);
        int crcAt = (int)Align4((uint)end + 1);
        return end <= 0 || crcAt + 4 > link.Length
            ? null
            : (Encoding.UTF8.GetString(link, 0, end), BinaryPrimitives.ReadUInt32LittleEndian(link.AsSpan(crcAt)));
    }

    private static ulong Align4(uint value) => (value + 3UL) & ~3UL;

    private readonly record struct Section(uint Name, uint Type, ulong Offset, ulong Size, uint Link)
    {
        public static Section Read(ReadOnlySpan<byte> entry) => new(
            Name: BinaryPrimitives.ReadUInt32LittleEndian(entry),
            Type: BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]),
            Offset: BinaryPrimitives.ReadUInt64LittleEndian(entry[24..]),
            Size: BinaryPrimitives.ReadUInt64LittleEndian(entry[32..]),
            Link: BinaryPrimitives.ReadUInt32LittleEndian(entry[40..]));
    }
}
