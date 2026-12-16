// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using DumpMiner.Analysis;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Dumps;

/// <summary>
/// Reads a file's own headers before ClrMD does: whether it is empty, whether it starts like a dump of a format
/// DumpMiner reads, and whether it holds every byte its headers describe. A file cut short, as by a copy or download
/// that did not finish, otherwise reads as a dump whose runtime cannot be identified.
/// </summary>
internal static class DumpFileCheck
{
    private const string NotADumpHint =
        "DumpMiner reads Windows minidumps (written by dotnet-dump, procdump or Task Manager) and Linux and macOS core dumps (written by dotnet-dump, createdump or the operating system). Extract a dump that was compressed first. A dump whose first bytes were overwritten cannot be read.";

    private const string EmptyHint = "The dump was not written, or its copy did not finish. Copy it again, or take a new dump.";

    private const uint MachOMagic32 = 0xFEED_FACE;
    private const uint MemoryListStream = 5;
    private const uint Memory64ListStream = 9;
    private const int MinidumpHeaderSize = 32;
    private const int Elf64HeaderSize = 64;
    private const int Elf32HeaderSize = 52;
    private const int Elf32ProgramHeaderSize = 32;
    private const ushort ManyProgramHeaders = 0xFFFF; // PN_XNUM

    // Bounds of a header that a writer made, beyond which the header is damaged rather than the file cut short.
    private const long MaxTableOffset = 1 << 20;
    private const long MaxTableBytes = 256L * 1024 * 1024;

    // Writers lay out a dump's parts one after another, padded to at most a page of 64 KiB; a larger gap or an overlap
    // means a damaged header.
    private const ulong MaxGap = 1 << 20;

    /// <summary>
    /// Checks the dump at <paramref name="path"/>, and returns how much of it is missing, or null when it holds every byte
    /// its headers describe, or when its headers are damaged in a way that does not tell.
    /// </summary>
    /// <exception cref="DumpFileException">The file is empty, or does not start with a header of a dump format DumpMiner reads.</exception>
    public static DumpTruncation? Check(string path)
    {
        using SafeFileHandle file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        long length = RandomAccess.GetLength(file);
        if (length == 0)
        {
            throw new DumpFileException(ErrorCode.DumpUnreadable, "This file is empty.", EmptyHint);
        }

        Span<byte> header = stackalloc byte[Elf64HeaderSize];
        header = header[..RandomAccess.Read(file, header, 0)];
        uint magic = header.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(header) : 0;
        if (magic is not (DumpFormat.MinidumpSignature or DumpFormat.ElfMagic or DumpFormat.MachOMagic64 or MachOMagic32))
        {
            throw new DumpFileException(ErrorCode.DumpUnreadable, "This file is not a memory dump: it does not start with a minidump, ELF core or Mach-O core header.", NotADumpHint);
        }

        try
        {
            return magic switch
            {
                DumpFormat.MinidumpSignature => Minidump(file, length, header),
                DumpFormat.ElfMagic when header.Length > 5 && header[5] == 1 && header[4] == 2 => Elf(file, length, header, Elf64HeaderSize),
                DumpFormat.ElfMagic when header.Length > 5 && header[5] == 1 && header[4] == 1 => Elf(file, length, header, Elf32HeaderSize),
                DumpFormat.MachOMagic64 => MachO(file, length, header),
                _ => null,
            };
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The header, stream directory, streams and saved memory of a minidump.</summary>
    private static DumpTruncation? Minidump(SafeFileHandle file, long length, ReadOnlySpan<byte> header)
    {
        if (length < MinidumpHeaderSize)
        {
            return DumpTruncation.OfHeader(length, MinidumpHeaderSize);
        }

        uint streams = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        long directory = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        long directoryEnd = directory + (12L * streams);
        if (directory < MinidumpHeaderSize || directory > MaxTableOffset || directoryEnd - directory > MaxTableBytes)
        {
            return null;
        }

        if (directoryEnd > length)
        {
            return DumpTruncation.OfTables(length, directoryEnd);
        }

        byte[] entries = Read(file, directory, directoryEnd - directory);
        var parts = new List<(ulong Start, ulong End)>();
        for (int i = 0; i < entries.Length; i += 12)
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(i));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(i + 4));
            long rva = BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(i + 8));
            if (size == 0)
            {
                continue;
            }

            parts.Add(((ulong)rva, (ulong)rva + size));
            if (rva + size > length)
            {
                continue;
            }

            switch (type)
            {
                case Memory64ListStream when size >= 16:
                    // MINIDUMP_MEMORY64_LIST: a 64-bit count, the file offset of the first range's bytes, then
                    // (start, size) pairs whose bytes follow one another from there.
                    byte[] list = Read(file, rva, size);
                    ulong count = BinaryPrimitives.ReadUInt64LittleEndian(list);
                    ulong start = BinaryPrimitives.ReadUInt64LittleEndian(list.AsSpan(8));
                    Require(count <= (ulong)(size - 16) / 16);
                    ulong saved = 0;
                    for (int d = 16; d < 16 + ((int)count * 16); d += 16)
                    {
                        saved = Add(saved, BinaryPrimitives.ReadUInt64LittleEndian(list.AsSpan(d + 8)));
                    }

                    if (saved > 0)
                    {
                        parts.Add((start, Add(start, saved)));
                    }

                    break;
                case MemoryListStream when size >= 4:
                    // MINIDUMP_MEMORY_LIST: a 32-bit count, then (start, 32-bit size, file offset) descriptors.
                    byte[] descriptors = Read(file, rva, size);
                    uint ranges = BinaryPrimitives.ReadUInt32LittleEndian(descriptors);
                    Require(ranges <= (size - 4) / 16);
                    for (int d = 4; d < 4 + ((int)ranges * 16); d += 16)
                    {
                        uint bytes = BinaryPrimitives.ReadUInt32LittleEndian(descriptors.AsSpan(d + 8));
                        ulong at = BinaryPrimitives.ReadUInt32LittleEndian(descriptors.AsSpan(d + 12));
                        if (bytes > 0)
                        {
                            parts.Add((at, at + bytes));
                        }
                    }

                    break;
            }
        }

        return Measure(length, directoryEnd, parts);
    }

    /// <summary>The header, program headers and segments of a 64-bit or 32-bit little-endian ELF file.</summary>
    private static DumpTruncation? Elf(SafeFileHandle file, long length, ReadOnlySpan<byte> header, int headerSize)
    {
        if (length < headerSize)
        {
            return DumpTruncation.OfHeader(length, headerSize);
        }

        // Elf64_Ehdr: e_phoff at 32, e_shoff at 40, e_phentsize at 54, e_phnum at 56. Elf32_Ehdr: e_phoff at 28, e_shoff
        // at 32, e_phentsize at 42, e_phnum at 44. With PN_XNUM program headers, section header 0's sh_info has the count.
        bool wide = headerSize == Elf64HeaderSize;
        ulong tableOffset = wide ? BinaryPrimitives.ReadUInt64LittleEndian(header[32..]) : BinaryPrimitives.ReadUInt32LittleEndian(header[28..]);
        ulong sectionOffset = wide ? BinaryPrimitives.ReadUInt64LittleEndian(header[40..]) : BinaryPrimitives.ReadUInt32LittleEndian(header[32..]);
        int entryBytes = BinaryPrimitives.ReadUInt16LittleEndian(header[(wide ? 54 : 42)..]);
        long count = BinaryPrimitives.ReadUInt16LittleEndian(header[(wide ? 56 : 44)..]);
        if (entryBytes != (wide ? DumpFormat.ElfProgramHeaderSize : Elf32ProgramHeaderSize) || tableOffset < (ulong)headerSize || tableOffset > MaxTableOffset)
        {
            return null;
        }

        long tablesEnd = (long)tableOffset + (count * entryBytes);
        if (count == ManyProgramHeaders)
        {
            int sectionBytes = wide ? 64 : 40;
            if (sectionOffset < (ulong)headerSize || sectionOffset > (ulong)MaxTableBytes)
            {
                return null;
            }

            if ((long)sectionOffset + sectionBytes > length)
            {
                return DumpTruncation.OfTables(length, (long)sectionOffset + sectionBytes);
            }

            count = BinaryPrimitives.ReadUInt32LittleEndian(Read(file, (long)sectionOffset, sectionBytes).AsSpan(wide ? 44 : 28));
            tablesEnd = Math.Max((long)tableOffset + (count * entryBytes), (long)sectionOffset + sectionBytes);
        }

        if (count * entryBytes > MaxTableBytes)
        {
            return null;
        }

        if (tablesEnd > length)
        {
            return DumpTruncation.OfTables(length, tablesEnd);
        }

        // Elf64_Phdr: p_offset at 8, p_filesz at 32. Elf32_Phdr: p_offset at 4, p_filesz at 16.
        byte[] table = Read(file, (long)tableOffset, count * entryBytes);
        var parts = new List<(ulong Start, ulong End)>();
        for (int offset = 0; offset < table.Length; offset += entryBytes)
        {
            ReadOnlySpan<byte> entry = table.AsSpan(offset, entryBytes);
            ulong start = wide ? BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]) : BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            ulong size = wide ? BinaryPrimitives.ReadUInt64LittleEndian(entry[32..]) : BinaryPrimitives.ReadUInt32LittleEndian(entry[16..]);
            if (size > 0)
            {
                parts.Add((start, Add(start, size)));
            }
        }

        return Measure(length, tablesEnd, parts);
    }

    /// <summary>The header, load commands and segments of a 64-bit Mach-O file.</summary>
    private static DumpTruncation? MachO(SafeFileHandle file, long length, ReadOnlySpan<byte> header)
    {
        if (length < DumpFormat.MachOHeaderSize)
        {
            return DumpTruncation.OfHeader(length, DumpFormat.MachOHeaderSize);
        }

        uint commandCount = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
        long commandBytes = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
        if (commandBytes > MaxTableBytes)
        {
            return null;
        }

        long tablesEnd = DumpFormat.MachOHeaderSize + commandBytes;
        if (tablesEnd > length)
        {
            return DumpTruncation.OfTables(length, tablesEnd);
        }

        List<MachOSegment> segments = DumpFormat.MachOSegments(Read(file, DumpFormat.MachOHeaderSize, commandBytes), commandCount) ?? throw new InvalidDataException();
        return Measure(length, tablesEnd, [.. segments.Where(static s => s.FileSize > 0).Select(static s => (s.FileOffset, Add(s.FileOffset, s.FileSize)))]);
    }

    /// <summary>
    /// The truncation of a file whose headers end at <paramref name="tablesEnd"/> and describe <paramref name="parts"/>,
    /// when they reach past its end and follow one another as a writer lays them out.
    /// </summary>
    internal static DumpTruncation? Measure(long length, long tablesEnd, IReadOnlyCollection<(ulong Start, ulong End)> parts)
    {
        ulong described = parts.Select(static p => p.End).DefaultIfEmpty((ulong)tablesEnd).Max();
        if (described <= (ulong)length)
        {
            return null;
        }

        ulong end = (ulong)tablesEnd;
        foreach ((ulong start, ulong stop) in parts.OrderBy(static p => p.Start))
        {
            if (start < end || start - end > MaxGap)
            {
                return null;
            }

            end = stop;
        }

        return described > long.MaxValue ? null : DumpTruncation.Of(length, (long)described);
    }

    private static byte[] Read(SafeFileHandle file, long offset, long length)
    {
        Require(length is >= 0 and <= MaxTableBytes);
        byte[] bytes = new byte[length];
        Require(DumpFormat.TryRead(file, offset, bytes));
        return bytes;
    }

    private static ulong Add(ulong a, ulong b) => a <= ulong.MaxValue - b ? a + b : throw new InvalidDataException();

    private static void Require(bool condition)
    {
        if (!condition)
        {
            throw new InvalidDataException();
        }
    }
}

/// <summary>A dump file shorter than its own headers describe.</summary>
/// <param name="FileBytes">The file's length.</param>
/// <param name="DescribedBytes">The length its headers describe, or the least they need when <paramref name="Extent"/> says so.</param>
/// <param name="Extent">How much of the headers the file holds.</param>
internal sealed record DumpTruncation(long FileBytes, long DescribedBytes, TruncationExtent Extent)
{
    /// <summary>The file has its headers, which describe <paramref name="described"/> bytes.</summary>
    public static DumpTruncation Of(long length, long described) => new(length, described, TruncationExtent.Parts);

    /// <summary>The file ends inside its headers, which take at least <paramref name="described"/> bytes.</summary>
    public static DumpTruncation OfTables(long length, long described) => new(length, described, TruncationExtent.Tables);

    /// <summary>The file ends inside its fixed header of <paramref name="headerSize"/> bytes.</summary>
    public static DumpTruncation OfHeader(long length, int headerSize) => new(length, headerSize, TruncationExtent.Header);

    /// <summary>What is missing, as a sentence.</summary>
    public string Message => Extent switch
    {
        TruncationExtent.Header => string.Create(CultureInfo.InvariantCulture, $"This dump file is incomplete: it has {FileBytes:N0} bytes, but its header alone takes {DescribedBytes:N0}."),
        TruncationExtent.Tables => string.Create(CultureInfo.InvariantCulture, $"This dump file is incomplete: it has {FileBytes:N0} bytes, but its headers describe at least {DescribedBytes:N0}."),
        _ => string.Create(CultureInfo.InvariantCulture, $"This dump file is incomplete: it has {FileBytes:N0} of the {DescribedBytes:N0} bytes its headers describe."),
    };
}

/// <summary>How much of its headers a dump file that was cut short holds.</summary>
internal enum TruncationExtent
{
    /// <summary>The headers whole, which describe more bytes than the file holds.</summary>
    Parts,

    /// <summary>The fixed header, but not all of the tables it points to.</summary>
    Tables,

    /// <summary>Not even the fixed header.</summary>
    Header,
}

/// <summary>A file that DumpMiner cannot open as a dump, found from its own headers; the message says why.</summary>
public sealed class DumpFileException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="code"><see cref="ErrorCode.DumpUnreadable"/> or <see cref="ErrorCode.DumpTruncated"/>.</param>
    /// <param name="message">What is wrong with the file.</param>
    /// <param name="hint">What to do about it.</param>
    /// <param name="innerException">What ClrMD threw on the file, if it tried.</param>
    public DumpFileException(ErrorCode code, string message, string hint, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        Hint = hint;
    }

    /// <inheritdoc/>
    public DumpFileException()
    {
    }

    /// <inheritdoc/>
    public DumpFileException(string message)
        : base(message)
    {
    }

    /// <inheritdoc/>
    public DumpFileException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>What to do with a dump file that is incomplete.</summary>
    public const string TruncatedHint = "Copy it again, or take a new dump.";

    /// <summary>Gets the kind of error: <see cref="ErrorCode.DumpUnreadable"/> or <see cref="ErrorCode.DumpTruncated"/>.</summary>
    public ErrorCode Code { get; } = ErrorCode.DumpUnreadable;

    /// <summary>Gets what to do about it.</summary>
    public string? Hint { get; }
}
