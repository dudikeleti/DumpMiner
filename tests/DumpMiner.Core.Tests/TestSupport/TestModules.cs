// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;

namespace DumpMiner.Tests.TestSupport;

/// <summary>Builds minimal module files with just the headers that DumpMiner reads.</summary>
internal static class TestModules
{
    public const ushort ElfX64 = 62;
    public const ushort ElfArm64 = 183;

    public static byte[] Note(uint type, string name, byte[] desc)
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

    public static byte[] BuildIdNote(byte[] buildId) => Note(type: 3, "GNU", buildId);

    /// <summary>An ELF file with one PT_NOTE segment holding <paramref name="notes"/>.</summary>
    /// <param name="sectionHeadersEnd">File offset where the section header table ends; 0 for none.</param>
    public static byte[] Elf(bool is64Bit, byte[][] notes, ushort machine = ElfX64, ulong sectionHeadersEnd = 0)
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
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x12), machine);
        const ushort shEntrySize = 64;
        ulong shOffset = sectionHeadersEnd == 0 ? 0 : sectionHeadersEnd - shEntrySize;
        if (is64Bit)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(0x20), (ulong)phOffset);
            BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(0x28), shOffset);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x36), (ushort)phEntrySize);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x38), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x3A), shEntrySize);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x3C), (ushort)(shOffset == 0 ? 0 : 1));
            var ph = file.AsSpan(phOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(ph, 4); // PT_NOTE
            BinaryPrimitives.WriteUInt64LittleEndian(ph[8..], (ulong)noteOffset);
            BinaryPrimitives.WriteUInt64LittleEndian(ph[0x20..], (ulong)noteBytes.Length);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x1C), (uint)phOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x20), (uint)shOffset);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x2A), (ushort)phEntrySize);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x2C), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x2E), shEntrySize);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x30), (ushort)(shOffset == 0 ? 0 : 1));
            var ph = file.AsSpan(phOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(ph, 4); // PT_NOTE
            BinaryPrimitives.WriteUInt32LittleEndian(ph[4..], (uint)noteOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(ph[16..], (uint)noteBytes.Length);
        }

        noteBytes.CopyTo(file, noteOffset);
        return file;
    }

    /// <summary>A 64-bit ELF library whose GNU build ID is <paramref name="buildIdHex"/>, optionally carrying a runtime version stamp.</summary>
    public static byte[] ElfLibrary(string buildIdHex, ushort machine = ElfX64, string? stamp = null)
    {
        byte[] elf = Elf(is64Bit: true, notes: [BuildIdNote(Convert.FromHexString(buildIdHex))], machine);
        return stamp is null ? elf : [.. elf, .. System.Text.Encoding.ASCII.GetBytes($"@(#)Version {stamp}\0")];
    }

    /// <summary>A 64-bit PE library without sections, for x64 Windows unless told otherwise.</summary>
    public static byte[] PELibrary(ushort machine = 0x8664, int timeStamp = 0)
    {
        var file = new byte[0x200];
        "MZ"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x3C), 0x80);
        "PE\0\0"u8.CopyTo(file.AsSpan(0x80));
        var coff = file.AsSpan(0x84);
        BinaryPrimitives.WriteUInt16LittleEndian(coff, machine);
        BinaryPrimitives.WriteInt32LittleEndian(coff[4..], timeStamp);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[16..], 240);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[18..], 0x2022); // executable, large addresses, DLL
        var optional = file.AsSpan(0x98);
        BinaryPrimitives.WriteUInt16LittleEndian(optional, 0x20B); // PE32+
        BinaryPrimitives.WriteUInt32LittleEndian(optional[32..], 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(optional[36..], 0x200);
        BinaryPrimitives.WriteUInt32LittleEndian(optional[56..], 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(optional[60..], 0x200);
        BinaryPrimitives.WriteUInt32LittleEndian(optional[108..], 16);
        return file;
    }

    public static byte[] MachO(byte[] uuid)
    {
        const int headerSize = 32;
        const int segmentCommandSize = 72;
        const int uuidCommandSize = 24;
        var file = new byte[headerSize + segmentCommandSize + uuidCommandSize];
        BinaryPrimitives.WriteUInt32LittleEndian(file, 0xFEEDFACF);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 0x0100000C); // CPU_TYPE_ARM64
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
