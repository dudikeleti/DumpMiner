// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using static DumpMiner.Tests.TestSupport.DumpFiles;

namespace DumpMiner.Tests.Dumps;

/// <summary>
/// A file is checked from its own headers before ClrMD reads it: an empty file and one that is not a dump are named as
/// such, and a dump cut short says how much of it is there, instead of reading as a dump whose runtime is unknown.
/// </summary>
public sealed class DumpFileCheckTests : IDisposable
{
    private const int Page = 0x1000;

    private readonly string _file = Path.GetTempFileName();

    public void Dispose() => File.Delete(_file);

    [Fact]
    public void An_empty_file_is_named_as_such()
    {
        var error = Assert.Throws<DumpFileException>(() => DumpFileCheck.Check(_file));

        Assert.Equal((ErrorCode.DumpUnreadable, "This file is empty."), (error.Code, error.Message));
        Assert.Equal("The dump was not written, or its copy did not finish. Copy it again, or take a new dump.", error.Hint);
    }

    [Theory]
    [InlineData("{\"schemaVersion\":\"1.0\"}")]
    [InlineData("MZ\u0090\u0000 a Windows program")]
    [InlineData("ELF")]
    public void A_file_that_does_not_start_like_a_dump_is_not_a_memory_dump(string content)
    {
        File.WriteAllBytes(_file, Encoding.Latin1.GetBytes(content));

        var error = Assert.Throws<DumpFileException>(() => DumpFileCheck.Check(_file));

        Assert.Equal(ErrorCode.DumpUnreadable, error.Code);
        Assert.Equal("This file is not a memory dump: it does not start with a minidump, ELF core or Mach-O core header.", error.Message);
        Assert.StartsWith("DumpMiner reads Windows minidumps (written by dotnet-dump, procdump or Task Manager) and Linux and macOS core dumps", error.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public void Random_bytes_are_not_a_memory_dump()
    {
        byte[] random = new byte[1 << 16];
        new Random(7).NextBytes(random);
        random[0] = (byte)'x';
        File.WriteAllBytes(_file, random);

        Assert.Equal(ErrorCode.DumpUnreadable, Assert.Throws<DumpFileException>(() => DumpFileCheck.Check(_file)).Code);
    }

    [Fact]
    public void A_complete_elf_core_is_not_cut_short()
    {
        File.WriteAllBytes(_file, Elf64((Page, 0x300), (2 * Page, 4 * Page), (6 * Page, Page)));

        Assert.Null(DumpFileCheck.Check(_file));
    }

    [Theory]
    [InlineData(7 * Page - 1)]
    [InlineData(5 * Page)]
    [InlineData(Page + 0x10)]
    public void An_elf_core_cut_inside_its_segments_says_how_much_of_it_is_there(int length)
    {
        File.WriteAllBytes(_file, Elf64((Page, 0x300), (2 * Page, 4 * Page), (6 * Page, Page))[..length]);

        DumpTruncation truncation = Assert.IsType<DumpTruncation>(DumpFileCheck.Check(_file));

        Assert.Equal((length, 7L * Page), (truncation.FileBytes, truncation.DescribedBytes));
        Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"This dump file is incomplete: it has {length:N0} of the 28,672 bytes its headers describe."), truncation.Message);
    }

    [Fact]
    public void An_elf_core_cut_inside_its_program_headers_says_how_much_they_take_at_least()
    {
        File.WriteAllBytes(_file, Elf64((Page, 0x300), (2 * Page, Page))[..100]);

        DumpTruncation truncation = Assert.IsType<DumpTruncation>(DumpFileCheck.Check(_file));

        Assert.Equal("This dump file is incomplete: it has 100 bytes, but its headers describe at least 176.", truncation.Message);
    }

    [Fact]
    public void An_elf_core_cut_inside_its_header_says_how_much_the_header_takes()
    {
        File.WriteAllBytes(_file, Elf64((Page, 0x300))[..16]);

        Assert.Equal("This dump file is incomplete: it has 16 bytes, but its header alone takes 64.", DumpFileCheck.Check(_file)?.Message);
    }

    [Fact]
    public void A_32_bit_elf_core_is_measured_by_its_own_layout()
    {
        byte[] core = Elf32((Page, 0x300), (2 * Page, 2 * Page));

        File.WriteAllBytes(_file, core);
        Assert.Null(DumpFileCheck.Check(_file));

        File.WriteAllBytes(_file, core[..(3 * Page)]);
        Assert.Equal((3L * Page, 4L * Page), DumpFileCheck.Check(_file) is { } t ? (t.FileBytes, t.DescribedBytes) : default);
    }

    [Fact]
    public void An_elf_core_with_more_program_headers_than_its_header_holds_takes_the_count_from_section_zero()
    {
        byte[] core = Elf64((Page, 0x300), (2 * Page, Page));
        byte[] withSection = new byte[core.Length];
        core.CopyTo(withSection, 0);

        // e_phnum is PN_XNUM; section header 0, after the program headers, has the count in sh_info.
        BinaryPrimitives.WriteUInt16LittleEndian(withSection.AsSpan(56), 0xFFFF);
        BinaryPrimitives.WriteUInt64LittleEndian(withSection.AsSpan(40), 0x400);
        BinaryPrimitives.WriteUInt32LittleEndian(withSection.AsSpan(0x400 + 44), 2);
        File.WriteAllBytes(_file, withSection[..(2 * Page)]);

        Assert.Equal((2L * Page, 3L * Page), DumpFileCheck.Check(_file) is { } t ? (t.FileBytes, t.DescribedBytes) : default);
    }

    [Theory]
    [InlineData(0x1_0000_0000_0000UL)]
    [InlineData(Page + 0x100UL)]
    public void A_damaged_program_header_is_not_taken_for_a_cut(ulong offset)
    {
        // A segment far past the one before it, or overlapping it, is no layout a writer makes: the header is damaged,
        // and the file is not called incomplete for it.
        byte[] core = Elf64((Page, 0x300), (2 * Page, Page));
        BinaryPrimitives.WriteUInt64LittleEndian(core.AsSpan(64 + 56 + 8), offset);
        BinaryPrimitives.WriteUInt64LittleEndian(core.AsSpan(64 + 56 + 32), 4 * Page);
        File.WriteAllBytes(_file, core);

        Assert.Null(DumpFileCheck.Check(_file));
    }

    [Fact]
    public void A_damaged_table_offset_is_not_taken_for_a_cut()
    {
        byte[] core = Elf64((Page, 0x300));
        BinaryPrimitives.WriteUInt64LittleEndian(core.AsSpan(32), 0x7FFF_0000_0000);
        File.WriteAllBytes(_file, core);

        Assert.Null(DumpFileCheck.Check(_file));
    }

    [Fact]
    public void A_minidump_holds_its_streams_and_the_memory_its_lists_describe()
    {
        byte[] dump = Minidump64(memory: [0x2000, 0x3000], listed: [0x100]);

        File.WriteAllBytes(_file, dump);
        Assert.Null(DumpFileCheck.Check(_file));

        File.WriteAllBytes(_file, dump[..^0x1000]);
        DumpTruncation truncation = Assert.IsType<DumpTruncation>(DumpFileCheck.Check(_file));
        Assert.Equal((dump.Length - 0x1000L, (long)dump.Length), (truncation.FileBytes, truncation.DescribedBytes));
    }

    [Fact]
    public void A_minidump_cut_inside_its_stream_directory_says_how_much_it_takes_at_least()
    {
        File.WriteAllBytes(_file, Minidump64(memory: [0x2000], listed: [])[..40]);

        Assert.Equal("This dump file is incomplete: it has 40 bytes, but its headers describe at least 56.", DumpFileCheck.Check(_file)?.Message);
    }

    [Fact]
    public void A_mach_o_core_holds_each_segment_up_to_its_file_size()
    {
        byte[] header = MachO(
            Segment(address: 0x1_0000_0000, vmSize: 0x8000, fileSize: 0x4000, fileOffset: 0x4000),
            Segment(address: 0x2_0000_0000, vmSize: 0x4000, fileSize: 0x4000, fileOffset: 0x8000));
        byte[] core = new byte[0xC000];
        header.CopyTo(core, 0);

        File.WriteAllBytes(_file, core);
        Assert.Null(DumpFileCheck.Check(_file));

        File.WriteAllBytes(_file, core[..0x9000]);
        Assert.Equal("This dump file is incomplete: it has 36,864 of the 49,152 bytes its headers describe.", DumpFileCheck.Check(_file)?.Message);
    }

    [Fact]
    public void Opening_a_cut_dump_that_ClrMD_finds_no_runtime_in_reports_the_cut()
    {
        File.WriteAllBytes(_file, Elf64((Page, 0x300), (2 * Page, 4 * Page))[..(3 * Page)]);

        var error = Assert.Throws<DumpFileException>(() => DumpSession.Open(_file, cancellationToken: TestContext.Current.CancellationToken).Dispose());

        Assert.Equal(ErrorCode.DumpTruncated, error.Code);
        Assert.Equal("This dump file is incomplete: it has 12,288 of the 24,576 bytes its headers describe.", error.Message);
        Assert.Equal("Copy it again, or take a new dump.", error.Hint);
    }

    [Fact]
    public void Opening_an_empty_file_says_it_is_empty()
    {
        Assert.Equal("This file is empty.", Assert.Throws<DumpFileException>(() => DumpSession.Open(_file, cancellationToken: TestContext.Current.CancellationToken).Dispose()).Message);
    }

    /// <summary>
    /// A 64-bit ELF core whose program headers describe <paramref name="segments"/>, the first a note and the rest loads,
    /// each at its file offset; the file ends with the last.
    /// </summary>
    private static byte[] Elf64(params (int Offset, int Size)[] segments)
    {
        const int HeaderSize = 64, EntrySize = 56;
        byte[] file = new byte[Math.Max(HeaderSize + (EntrySize * segments.Length), segments.Max(static s => s.Offset + s.Size))];
        "\u007FELF"u8.CopyTo(file);
        file[4] = 2;
        file[5] = 1;
        file[6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(16), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(18), 62);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(32), HeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(52), HeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(54), EntrySize);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(56), (ushort)segments.Length);
        foreach (var (index, (offset, size)) in segments.Index())
        {
            Span<byte> entry = file.AsSpan(HeaderSize + (index * EntrySize), EntrySize);
            BinaryPrimitives.WriteUInt32LittleEndian(entry, index == 0 ? 4u : 1u);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[8..], (ulong)offset);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[16..], 0x10_0000UL * (ulong)index);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[32..], (ulong)size);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[40..], (ulong)size);
        }

        return file;
    }

    /// <summary>A 32-bit ELF core laid out as <see cref="Elf64"/> lays out a 64-bit one.</summary>
    private static byte[] Elf32(params (int Offset, int Size)[] segments)
    {
        const int HeaderSize = 52, EntrySize = 32;
        byte[] file = new byte[segments.Max(static s => s.Offset + s.Size)];
        "\u007FELF"u8.CopyTo(file);
        file[4] = 1;
        file[5] = 1;
        file[6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(16), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28), HeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(40), HeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(42), EntrySize);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(44), (ushort)segments.Length);
        foreach (var (index, (offset, size)) in segments.Index())
        {
            Span<byte> entry = file.AsSpan(HeaderSize + (index * EntrySize), EntrySize);
            BinaryPrimitives.WriteUInt32LittleEndian(entry, index == 0 ? 4u : 1u);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], (uint)offset);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[16..], (uint)size);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[20..], (uint)size);
        }

        return file;
    }

    /// <summary>
    /// A minidump with a memory list of <paramref name="listed"/> ranges and a 64-bit memory list of
    /// <paramref name="memory"/> ranges, whose bytes end the file.
    /// </summary>
    private static byte[] Minidump64(int[] memory, int[] listed)
    {
        const int HeaderSize = 32;
        int directory = HeaderSize;
        int list = directory + (2 * 12);
        int listSize = 4 + (16 * listed.Length);
        int list64 = list + listSize;
        int list64Size = 16 + (16 * memory.Length);
        int listedBytes = list64 + list64Size;
        int saved = listedBytes + listed.Sum();
        byte[] file = new byte[saved + memory.Sum()];
        BinaryPrimitives.WriteUInt32LittleEndian(file, 0x504D444D);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 0xA793);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)directory);
        WriteEntry(0, type: 5, listSize, list);
        WriteEntry(1, type: 9, list64Size, list64);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(list), (uint)listed.Length);
        int at = listedBytes;
        foreach (var (index, size) in listed.Index())
        {
            Span<byte> d = file.AsSpan(list + 4 + (16 * index), 16);
            BinaryPrimitives.WriteUInt64LittleEndian(d, 0x1000UL * (ulong)(index + 1));
            BinaryPrimitives.WriteUInt32LittleEndian(d[8..], (uint)size);
            BinaryPrimitives.WriteUInt32LittleEndian(d[12..], (uint)at);
            at += size;
        }

        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(list64), (ulong)memory.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(list64 + 8), (ulong)saved);
        foreach (var (index, size) in memory.Index())
        {
            Span<byte> d = file.AsSpan(list64 + 16 + (16 * index), 16);
            BinaryPrimitives.WriteUInt64LittleEndian(d, 0x7F00_0000_0000UL + (0x10_0000UL * (ulong)index));
            BinaryPrimitives.WriteUInt64LittleEndian(d[8..], (ulong)size);
        }

        return file;

        void WriteEntry(int index, uint type, int size, int rva)
        {
            Span<byte> entry = file.AsSpan(directory + (12 * index), 12);
            BinaryPrimitives.WriteUInt32LittleEndian(entry, type);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], (uint)size);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], (uint)rva);
        }
    }
}
