// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.PortableExecutable;

namespace DumpMiner.Dumps;

/// <summary>Reads the <see cref="ModuleIdentity"/> of a native module file on disk (ELF, Mach-O or PE).</summary>
public static class ModuleIdentityReader
{
    private const uint PtNote = 4;
    private const uint NtGnuBuildId = 3;
    private const uint LcUuid = 0x1B;
    private const int MaxHeaderBytes = 1 << 20;

    /// <summary>
    /// Returns the identity of the file at <paramref name="path"/>, or <see langword="null"/> when the file
    /// does not exist, cannot be read, or is not a supported module format.
    /// </summary>
    public static ModuleIdentity? TryRead(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return TryRead(stream);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Returns the identity of the module in <paramref name="stream"/>, or <see langword="null"/>.</summary>
    public static ModuleIdentity? TryRead(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        Span<byte> magic = stackalloc byte[4];
        stream.Position = 0;
        if (stream.ReadAtLeast(magic, 4, throwOnEndOfStream: false) < 4)
        {
            return null;
        }

        stream.Position = 0;
        if (magic is [0x7F, (byte)'E', (byte)'L', (byte)'F'])
        {
            return ReadElf(stream);
        }

        if (magic is [(byte)'M', (byte)'Z', _, _])
        {
            return ReadPe(stream);
        }

        uint machMagic = BinaryPrimitives.ReadUInt32LittleEndian(magic);
        if (machMagic is 0xFEEDFACF or 0xFEEDFACE)
        {
            return ReadMachO(stream, is64Bit: machMagic == 0xFEEDFACF);
        }

        return null;
    }

    private static ModuleIdentity? ReadPe(Stream stream)
    {
        try
        {
            using var reader = new PEReader(stream, PEStreamOptions.LeaveOpen);
            var headers = reader.PEHeaders;
            if (headers.PEHeader is null)
            {
                return null;
            }

            return new ModuleIdentity(null, headers.CoffHeader.TimeDateStamp, headers.PEHeader.SizeOfImage);
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    private static ModuleIdentity? ReadElf(Stream stream)
    {
        byte[] header = ReadBytes(stream, 0, 64);
        if (header.Length < 52 || header[5] != 1)
        {
            return null; // Too short, or big-endian: no supported .NET platform uses big-endian ELF.
        }

        bool is64Bit = header[4] == 2;
        ulong phOffset = is64Bit ? BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(0x20)) : BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x1C));
        int phEntrySize = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(is64Bit ? 0x36 : 0x2A));
        int phCount = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(is64Bit ? 0x38 : 0x2C));
        if (phEntrySize < (is64Bit ? 56 : 32) || phCount == 0)
        {
            return null;
        }

        byte[] table = ReadBytes(stream, (long)phOffset, phEntrySize * phCount);
        for (int i = 0; i + phEntrySize <= table.Length; i += phEntrySize)
        {
            var entry = table.AsSpan(i, phEntrySize);
            if (BinaryPrimitives.ReadUInt32LittleEndian(entry) != PtNote)
            {
                continue;
            }

            ulong offset = is64Bit ? BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]) : BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            ulong size = is64Bit ? BinaryPrimitives.ReadUInt64LittleEndian(entry[0x20..]) : BinaryPrimitives.ReadUInt32LittleEndian(entry[16..]);
            if (size is 0 or > MaxHeaderBytes)
            {
                continue;
            }

            string? buildId = FindGnuBuildId(ReadBytes(stream, (long)offset, (int)size));
            if (buildId is not null)
            {
                return new ModuleIdentity(buildId, 0, 0);
            }
        }

        return null;
    }

    private static string? FindGnuBuildId(ReadOnlySpan<byte> notes)
    {
        while (notes.Length >= 12)
        {
            int nameSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(notes);
            int descSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(notes[4..]);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(notes[8..]);
            int nameStart = 12;
            int descStart = nameStart + Align4(nameSize);
            int next = descStart + Align4(descSize);
            if (nameSize < 0 || descSize < 0 || next > notes.Length || next <= 0)
            {
                return null;
            }

            if (type == NtGnuBuildId && nameSize == 4 && notes.Slice(nameStart, 4).SequenceEqual("GNU\0"u8) && descSize > 0)
            {
                return Convert.ToHexString(notes.Slice(descStart, descSize));
            }

            notes = notes[next..];
        }

        return null;
    }

    private static ModuleIdentity? ReadMachO(Stream stream, bool is64Bit)
    {
        int headerSize = is64Bit ? 32 : 28;
        byte[] header = ReadBytes(stream, 0, headerSize);
        if (header.Length < headerSize)
        {
            return null;
        }

        int commandCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16));
        int commandsSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20));
        if (commandsSize is <= 0 or > MaxHeaderBytes)
        {
            return null;
        }

        ReadOnlySpan<byte> commands = ReadBytes(stream, headerSize, commandsSize);
        for (int i = 0; i < commandCount && commands.Length >= 8; i++)
        {
            uint command = BinaryPrimitives.ReadUInt32LittleEndian(commands);
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(commands[4..]);
            if (size < 8 || size > commands.Length)
            {
                return null;
            }

            if (command == LcUuid && size >= 24)
            {
                return new ModuleIdentity(Convert.ToHexString(commands.Slice(8, 16)), 0, 0);
            }

            commands = commands[size..];
        }

        return null;
    }

    private static int Align4(int value) => (value + 3) & ~3;

    private static byte[] ReadBytes(Stream stream, long offset, int count)
    {
        if (offset < 0 || count <= 0 || count > MaxHeaderBytes || offset >= stream.Length)
        {
            return [];
        }

        var buffer = new byte[(int)Math.Min(count, stream.Length - offset)];
        stream.Position = offset;
        stream.ReadExactly(buffer);
        return buffer;
    }
}
