// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Dumps;
using DumpMiner.Tests.TestSupport;

namespace DumpMiner.Tests.Dumps;

public sealed class DumpModulesTests
{
    private const ulong Base = 0x7f12_3450_0000;
    private const ulong SegmentSize = 0x1800;
    private static readonly byte[] BuildId = [0x23, 0x1a, 0xb6, 0x5d, 0xd8, 0x67, 0xa1, 0x02, 0x3e, 0x4f];

    [Fact]
    public void A_shared_objects_build_id_is_read_from_its_note_at_its_load_address()
    {
        var memory = new RangeMemory(new() { [Base] = Elf(type: 3, loadAddress: 0, noteAddress: 0x238) });

        Assert.Equal(BuildId, DumpModules.ReadElf(memory, Base)?.BuildId.ToArray());
    }

    [Fact]
    public void An_executables_note_address_is_absolute()
    {
        const ulong Linked = 0x40_0000;
        var memory = new RangeMemory(new() { [Linked] = Elf(type: 2, loadAddress: Linked, noteAddress: Linked + 0x238) });

        Assert.Equal(BuildId, DumpModules.ReadElf(memory, Linked)?.BuildId.ToArray());
    }

    [Fact]
    public void A_shared_object_linked_above_zero_is_read_at_its_bias()
    {
        var memory = new RangeMemory(new() { [Base] = Elf(type: 3, loadAddress: 0x1000, noteAddress: 0x1238) });

        Assert.Equal(BuildId, DumpModules.ReadElf(memory, Base)?.BuildId.ToArray());
    }

    [Fact]
    public void An_elf_file_without_a_build_id_note_has_an_empty_one()
    {
        var memory = new RangeMemory(new() { [Base] = Elf(type: 3, loadAddress: 0, noteAddress: null) });

        Assert.Equal(0, DumpModules.ReadElf(memory, Base)?.BuildId.Length);
    }

    [Fact]
    public void An_elf_header_whose_program_headers_the_dump_lacks_has_an_empty_build_id()
    {
        var memory = new RangeMemory(new() { [Base] = Elf(type: 3, loadAddress: 0, noteAddress: 0x238)[..64] });

        Assert.Equal(0, DumpModules.ReadElf(memory, Base)?.BuildId.Length);
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(0x1000UL)]
    public void An_elf_images_size_is_what_its_segments_span_in_memory(ulong loadAddress)
    {
        byte[] elf = Elf(type: 3, loadAddress, noteAddress: null);

        Assert.Equal(SegmentSize, DumpModules.ReadElf(new RangeMemory(new() { [Base] = elf }), Base)?.Size);
        Assert.Equal(0UL, DumpModules.ReadElf(new RangeMemory(new() { [Base] = elf[..64] }), Base)?.Size);
    }

    [Theory]
    [InlineData(4)] // a core file
    [InlineData(1)] // a relocatable object
    public void Only_executables_and_shared_objects_count(ushort type)
    {
        var memory = new RangeMemory(new() { [Base] = Elf(type, loadAddress: 0, noteAddress: 0x238) });

        Assert.Null(DumpModules.ReadElf(memory, Base));
    }

    [Fact]
    public void A_pe_file_or_missing_memory_is_not_an_elf_file()
    {
        byte[] pe = new byte[0x1000];
        "MZ"u8.CopyTo(pe);
        var memory = new RangeMemory(new() { [Base] = pe });

        Assert.Null(DumpModules.ReadElf(memory, Base));
        Assert.Null(DumpModules.ReadElf(memory, Base + 0x10_0000));
    }

    /// <summary>
    /// The first page of a 64-bit little-endian ELF file: its header, a load segment of <see cref="SegmentSize"/> bytes at
    /// <paramref name="loadAddress"/>, and a note segment at <paramref name="noteAddress"/>, 0x238 bytes into the page, holding an ABI tag note and
    /// then the GNU build ID.
    /// </summary>
    private static byte[] Elf(ushort type, ulong loadAddress, ulong? noteAddress)
    {
        const int NoteOffset = 0x238;
        byte[] page = new byte[0x1000];
        Span<byte> p = page;
        "\u007fELF"u8.CopyTo(p);
        p[4] = 2;
        p[5] = 1;
        p[6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(p[16..], type);
        BinaryPrimitives.WriteUInt16LittleEndian(p[18..], 0x3E);
        BinaryPrimitives.WriteUInt64LittleEndian(p[32..], 64);
        BinaryPrimitives.WriteUInt16LittleEndian(p[54..], 56);
        BinaryPrimitives.WriteUInt16LittleEndian(p[56..], 2);

        Span<byte> load = p.Slice(64, 56);
        BinaryPrimitives.WriteUInt32LittleEndian(load, 1);
        BinaryPrimitives.WriteUInt64LittleEndian(load[16..], loadAddress);
        BinaryPrimitives.WriteUInt64LittleEndian(load[32..], 0x1000);
        BinaryPrimitives.WriteUInt64LittleEndian(load[40..], SegmentSize);

        Span<byte> notes = p[NoteOffset..];
        int length = Note(notes, "GNU\0"u8, 1, [0, 0, 0, 0, 3, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0]);
        length += Note(notes[length..], "GNU\0"u8, 3, BuildId);
        if (noteAddress is { } address)
        {
            Span<byte> note = p.Slice(64 + 56, 56);
            BinaryPrimitives.WriteUInt32LittleEndian(note, 4);
            BinaryPrimitives.WriteUInt64LittleEndian(note[8..], NoteOffset);
            BinaryPrimitives.WriteUInt64LittleEndian(note[16..], address);
            BinaryPrimitives.WriteUInt64LittleEndian(note[32..], (ulong)length);
        }

        return page;

        static int Note(Span<byte> at, ReadOnlySpan<byte> name, uint noteType, ReadOnlySpan<byte> description)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(at, (uint)name.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(at[4..], (uint)description.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(at[8..], noteType);
            name.CopyTo(at[12..]);
            int descriptionStart = 12 + ((name.Length + 3) & ~3);
            description.CopyTo(at[descriptionStart..]);
            return descriptionStart + ((description.Length + 3) & ~3);
        }
    }
}
