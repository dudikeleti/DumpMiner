// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Dumps;

public sealed class ModuleIdentityReaderTests
{
    private static readonly byte[] BuildId = Convert.FromHexString("8DC479724A302164FC65248E09495AFCD1387205");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reads_gnu_build_id_from_elf(bool is64Bit)
    {
        using var stream = new MemoryStream(Elf(is64Bit, notes: [Note(type: 1, "GNU", [1, 2, 3, 4]), Note(type: 3, "GNU", BuildId)]));

        var identity = ModuleIdentityReader.TryRead(stream);

        Assert.Equal(new ModuleIdentity("8DC479724A302164FC65248E09495AFCD1387205", 0, 0), identity);
    }

    [Fact]
    public void Elf_without_build_id_note_has_no_identity()
    {
        using var stream = new MemoryStream(Elf(is64Bit: true, notes: [Note(type: 3, "XYZ", BuildId)]));

        Assert.Null(ModuleIdentityReader.TryRead(stream));
    }

    [Fact]
    public void Reads_uuid_from_mach_o()
    {
        byte[] uuid = [.. Enumerable.Range(1, 16).Select(i => (byte)i)];
        using var stream = new MemoryStream(MachO(uuid));

        var identity = ModuleIdentityReader.TryRead(stream);

        Assert.Equal(new ModuleIdentity("0102030405060708090A0B0C0D0E0F10", 0, 0), identity);
    }

    [Fact]
    public void Reads_timestamp_and_image_size_from_pe()
    {
        // The test assembly itself is a PE file.
        var identity = ModuleIdentityReader.TryRead(typeof(ModuleIdentityReaderTests).Assembly.Location);

        Assert.NotNull(identity);
        Assert.Null(identity.BuildId);
        Assert.NotEqual(0, identity.ImageSize);
        Assert.True(identity.IsKnown);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0x7F, (byte)'E' })]
    [InlineData(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 })]
    [InlineData(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1 })]
    [InlineData(new byte[] { (byte)'M', (byte)'Z', 0, 0 })]
    public void Unsupported_or_truncated_input_has_no_identity(byte[] content)
    {
        using var stream = new MemoryStream(content);

        Assert.Null(ModuleIdentityReader.TryRead(stream));
    }

    [Fact]
    public void Missing_file_has_no_identity()
    {
        Assert.Null(ModuleIdentityReader.TryRead(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
    }

    private static byte[] Note(uint type, string name, byte[] desc)
    {
        byte[] nameBytes = [.. System.Text.Encoding.ASCII.GetBytes(name), 0];
        int nameSize = (nameBytes.Length + 3) & ~3;
        int descSize = (desc.Length + 3) & ~3;
        var note = new byte[12 + nameSize + descSize];
        BinaryPrimitives.WriteUInt32LittleEndian(note, (uint)nameBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(note.AsSpan(4), (uint)desc.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(note.AsSpan(8), type);
        nameBytes.CopyTo(note, 12);
        desc.CopyTo(note, 12 + nameSize);
        return note;
    }

    private static byte[] Elf(bool is64Bit, byte[][] notes)
    {
        byte[] noteBytes = [.. notes.SelectMany(n => n)];
        int headerSize = is64Bit ? 64 : 52;
        int phEntrySize = is64Bit ? 56 : 32;
        int phOffset = headerSize;
        int noteOffset = phOffset + phEntrySize;
        var file = new byte[noteOffset + noteBytes.Length];

        file[0] = 0x7F;
        file[1] = (byte)'E';
        file[2] = (byte)'L';
        file[3] = (byte)'F';
        file[4] = (byte)(is64Bit ? 2 : 1);
        file[5] = 1; // little-endian
        if (is64Bit)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(0x20), (ulong)phOffset);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x36), (ushort)phEntrySize);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x38), 1);
            var ph = file.AsSpan(phOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(ph, 4); // PT_NOTE
            BinaryPrimitives.WriteUInt64LittleEndian(ph[8..], (ulong)noteOffset);
            BinaryPrimitives.WriteUInt64LittleEndian(ph[0x20..], (ulong)noteBytes.Length);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x1C), (uint)phOffset);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x2A), (ushort)phEntrySize);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x2C), 1);
            var ph = file.AsSpan(phOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(ph, 4); // PT_NOTE
            BinaryPrimitives.WriteUInt32LittleEndian(ph[4..], (uint)noteOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(ph[16..], (uint)noteBytes.Length);
        }

        noteBytes.CopyTo(file, noteOffset);
        return file;
    }

    private static byte[] MachO(byte[] uuid)
    {
        const int headerSize = 32;
        const int segmentCommandSize = 72;
        const int uuidCommandSize = 24;
        var file = new byte[headerSize + segmentCommandSize + uuidCommandSize];
        BinaryPrimitives.WriteUInt32LittleEndian(file, 0xFEEDFACF);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), 2); // ncmds
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), segmentCommandSize + uuidCommandSize);

        var segment = file.AsSpan(headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(segment, 0x19); // LC_SEGMENT_64
        BinaryPrimitives.WriteUInt32LittleEndian(segment[4..], segmentCommandSize);

        var uuidCommand = file.AsSpan(headerSize + segmentCommandSize);
        BinaryPrimitives.WriteUInt32LittleEndian(uuidCommand, 0x1B); // LC_UUID
        BinaryPrimitives.WriteUInt32LittleEndian(uuidCommand[4..], uuidCommandSize);
        uuid.CopyTo(uuidCommand[8..]);
        return file;
    }
}
