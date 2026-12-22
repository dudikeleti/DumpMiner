// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace DumpMiner.Dumps;

/// <summary>File format of a native module.</summary>
internal enum ModuleFormat
{
    /// <summary>Portable Executable (Windows, and managed assemblies on every OS).</summary>
    PE,

    /// <summary>ELF (Linux).</summary>
    Elf,

    /// <summary>Mach-O (macOS).</summary>
    MachO,
}

/// <summary>What the headers of a module file say about it.</summary>
/// <param name="Format">File format.</param>
/// <param name="Architecture">Processor architecture, or <see langword="null"/> when the format names one DumpMiner does not know.</param>
/// <param name="Identity">Build identity, or <see langword="null"/> when the file does not record one.</param>
/// <param name="IsComplete">Whether the file is long enough to hold every section its headers describe.</param>
/// <param name="NativeMachine">
/// The machine in the header of a PE file with native code, which for ReadyToRun code also tells the operating system;
/// <see langword="null"/> for a file of IL alone, which runs the same everywhere.
/// </param>
internal sealed record ModuleFileInfo(ModuleFormat Format, Architecture? Architecture, ModuleIdentity? Identity, bool IsComplete, ushort? NativeMachine = null);

/// <summary>Reads the <see cref="ModuleIdentity"/> and format of a module file on disk (ELF, Mach-O or PE).</summary>
public static class ModuleIdentityReader
{
    private const uint PtLoad = 1;
    private const uint PtNote = 4;
    private const uint NtGnuBuildId = 3;
    private const uint LcSegment = 0x1;
    private const uint LcSegment64 = 0x19;
    private const uint LcUuid = 0x1B;
    private const int MaxHeaderBytes = 1 << 20;

    /// <summary>
    /// Returns the identity of the file at <paramref name="path"/>, or <see langword="null"/> when the file
    /// does not exist, cannot be read, or is not a supported module format.
    /// </summary>
    public static ModuleIdentity? TryRead(string path) => TryReadInfo(path)?.Identity;

    /// <summary>Returns the identity of the module in <paramref name="stream"/>, or <see langword="null"/>.</summary>
    public static ModuleIdentity? TryRead(Stream stream) => TryReadInfo(stream)?.Identity;

    /// <summary>
    /// Returns what the headers of the file at <paramref name="path"/> say, or <see langword="null"/> when the
    /// file does not exist, cannot be read, or is not a supported module format.
    /// </summary>
    internal static ModuleFileInfo? TryReadInfo(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return TryReadInfo(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Returns what the headers of the module in <paramref name="stream"/> say, or <see langword="null"/>.</summary>
    internal static ModuleFileInfo? TryReadInfo(Stream stream)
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

    private static ModuleFileInfo? ReadPe(Stream stream)
    {
        try
        {
            using var reader = new PEReader(stream, PEStreamOptions.LeaveOpen);
            var headers = reader.PEHeaders;
            if (headers.PEHeader is not { } peHeader)
            {
                return null;
            }

            // The certificate table is the only data directory addressed by file offset rather than RVA.
            long required = (long)peHeader.CertificateTableDirectory.RelativeVirtualAddress + peHeader.CertificateTableDirectory.Size;
            foreach (var section in headers.SectionHeaders)
            {
                required = Math.Max(required, (long)section.PointerToRawData + section.SizeOfRawData);
            }

            Architecture? architecture = headers.CoffHeader.Machine switch
            {
                Machine.Amd64 => Architecture.X64,
                Machine.I386 => Architecture.X86,
                Machine.Arm64 => Architecture.Arm64,
                Machine.ArmThumb2 => Architecture.Arm,
                _ => null,
            };

            var identity = new ModuleIdentity(null, headers.CoffHeader.TimeDateStamp, peHeader.SizeOfImage);
            bool isILAlone = headers.CorHeader is { ManagedNativeHeaderDirectory.Size: 0 } cor && cor.Flags.HasFlag(CorFlags.ILOnly);
            return new ModuleFileInfo(ModuleFormat.PE, architecture, identity, stream.Length >= required, isILAlone ? null : (ushort)headers.CoffHeader.Machine);
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    private static ModuleFileInfo? ReadElf(Stream stream)
    {
        byte[] header = ReadBytes(stream, 0, 64);
        if (header.Length < 52 || header[5] != 1)
        {
            return null; // Too short, or big-endian: no supported .NET platform uses big-endian ELF.
        }

        bool is64Bit = header[4] == 2;
        if (is64Bit && header.Length < 64)
        {
            return null;
        }

        var h = header.AsSpan();
        Architecture? architecture = BinaryPrimitives.ReadUInt16LittleEndian(h[0x12..]) switch
        {
            62 => Architecture.X64,
            3 => Architecture.X86,
            183 => Architecture.Arm64,
            40 => Architecture.Arm,
            243 => Architecture.RiscV64,
            258 => Architecture.LoongArch64,
            _ => null,
        };
        ulong phOffset = is64Bit ? BinaryPrimitives.ReadUInt64LittleEndian(h[0x20..]) : BinaryPrimitives.ReadUInt32LittleEndian(h[0x1C..]);
        ulong shOffset = is64Bit ? BinaryPrimitives.ReadUInt64LittleEndian(h[0x28..]) : BinaryPrimitives.ReadUInt32LittleEndian(h[0x20..]);
        int phEntrySize = BinaryPrimitives.ReadUInt16LittleEndian(h[(is64Bit ? 0x36 : 0x2A)..]);
        int phCount = BinaryPrimitives.ReadUInt16LittleEndian(h[(is64Bit ? 0x38 : 0x2C)..]);
        int shEntrySize = BinaryPrimitives.ReadUInt16LittleEndian(h[(is64Bit ? 0x3A : 0x2E)..]);
        int shCount = BinaryPrimitives.ReadUInt16LittleEndian(h[(is64Bit ? 0x3C : 0x30)..]);
        if (phEntrySize < (is64Bit ? 56 : 32) || phCount == 0)
        {
            return null;
        }

        ulong required = shOffset == 0 ? 0 : shOffset + ((ulong)shEntrySize * (ulong)shCount);
        string? buildId = null;
        byte[] table = ReadBytes(stream, (long)phOffset, phEntrySize * phCount);
        for (int i = 0; i + phEntrySize <= table.Length; i += phEntrySize)
        {
            var entry = table.AsSpan(i, phEntrySize);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            ulong offset = is64Bit ? BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]) : BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            ulong size = is64Bit ? BinaryPrimitives.ReadUInt64LittleEndian(entry[0x20..]) : BinaryPrimitives.ReadUInt32LittleEndian(entry[16..]);
            if (type == PtLoad)
            {
                required = Math.Max(required, offset + size);
            }
            else if (type == PtNote && buildId is null && size is > 0 and <= MaxHeaderBytes)
            {
                buildId = FindGnuBuildId(ReadBytes(stream, (long)offset, (int)size));
            }
        }

        var identity = buildId is null ? null : new ModuleIdentity(buildId, 0, 0);
        return new ModuleFileInfo(ModuleFormat.Elf, architecture, identity, (ulong)stream.Length >= required);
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

    private static ModuleFileInfo? ReadMachO(Stream stream, bool is64Bit)
    {
        int headerSize = is64Bit ? 32 : 28;
        byte[] header = ReadBytes(stream, 0, headerSize);
        if (header.Length < headerSize)
        {
            return null;
        }

        Architecture? architecture = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) switch
        {
            0x01000007 => Architecture.X64,
            0x0100000C => Architecture.Arm64,
            7 => Architecture.X86,
            12 => Architecture.Arm,
            _ => null,
        };
        int commandCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16));
        int commandsSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20));
        if (commandsSize is <= 0 or > MaxHeaderBytes)
        {
            return null;
        }

        ulong required = (ulong)(headerSize + commandsSize);
        string? uuid = null;
        ReadOnlySpan<byte> commands = ReadBytes(stream, headerSize, commandsSize);
        for (int i = 0; i < commandCount && commands.Length >= 8; i++)
        {
            uint command = BinaryPrimitives.ReadUInt32LittleEndian(commands);
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(commands[4..]);
            if (size < 8 || size > commands.Length)
            {
                return null;
            }

            switch (command)
            {
                case LcUuid when size >= 24:
                    uuid = Convert.ToHexString(commands.Slice(8, 16));
                    break;
                case LcSegment64 when size >= 56:
                    required = Math.Max(required, BinaryPrimitives.ReadUInt64LittleEndian(commands[40..]) + BinaryPrimitives.ReadUInt64LittleEndian(commands[48..]));
                    break;
                case LcSegment when size >= 40:
                    required = Math.Max(required, (ulong)BinaryPrimitives.ReadUInt32LittleEndian(commands[32..]) + BinaryPrimitives.ReadUInt32LittleEndian(commands[36..]));
                    break;
            }

            commands = commands[size..];
        }

        var identity = uuid is null ? null : new ModuleIdentity(uuid, 0, 0);
        return new ModuleFileInfo(ModuleFormat.MachO, architecture, identity, (ulong)stream.Length >= required);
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
