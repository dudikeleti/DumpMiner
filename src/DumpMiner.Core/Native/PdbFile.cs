// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Native;

/// <summary>
/// What a Windows PDB (the multi-stream format of Microsoft's linker, MSF 7.0) says about its module's functions: its
/// ID, to match it with the module, and its public symbols, by section and offset. A public symbol records no size.
/// </summary>
/// <param name="Id">The GUID the module's debug directory records for its PDB.</param>
/// <param name="Age">How many times the linker wrote the PDB for that GUID; the module records the age it was built with.</param>
/// <param name="Functions">The public symbols of code, by 1-based section number and offset in it.</param>
/// <param name="Procedures">
/// The functions the compiler described, with their sizes, also those other modules cannot call, such as static ones;
/// empty in a PDB stripped of private symbols, as symbol servers publish for most modules.
/// </param>
internal sealed record PdbFile(Guid Id, uint Age, IReadOnlyList<(ushort Section, uint Offset, string Name)> Functions, IReadOnlyList<(ushort Section, uint Offset, uint Size, string Name)> Procedures)
{
    private static readonly HashSet<ushort> ProcedureKinds = [0x110F, 0x1110, 0x1146, 0x1147, 0x1155, 0x1156];
    private const long MaxModuleBytes = 1L << 29;

    private const int InfoStream = 1;
    private const int DbiStream = 3;
    private const ushort SPub32 = 0x110E;
    private const uint PublicCode = 1;
    private const uint PublicFunction = 2;
    private const int MaxNameLength = 4096;
    private const long MaxStreamBytes = 1L << 30;

    private static ReadOnlySpan<byte> Magic => "Microsoft C/C++ MSF 7.00\r\n\u001aDS\0\0\0"u8;

    /// <summary>Reads the PDB at <paramref name="path"/>; null when it is not an MSF 7.0 PDB, or cannot be read.</summary>
    /// <param name="path">The file.</param>
    /// <param name="withFunctions">Whether to read the public symbols too, not only the ID.</param>
    public static PdbFile? TryRead(string path, bool withFunctions = true)
    {
        try
        {
            using SafeFileHandle file = File.OpenHandle(path);
            return Read(file, withFunctions);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    private static PdbFile? Read(SafeFileHandle file, bool withFunctions)
    {
        long length = RandomAccess.GetLength(file);
        byte[] super = new byte[56];
        if (RandomAccess.Read(file, super, 0) < super.Length || !super.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            return null;
        }

        uint blockSize = BinaryPrimitives.ReadUInt32LittleEndian(super.AsSpan(32));
        uint directoryBytes = BinaryPrimitives.ReadUInt32LittleEndian(super.AsSpan(44));
        uint blockMapBlock = BinaryPrimitives.ReadUInt32LittleEndian(super.AsSpan(52));
        if (blockSize is not (512 or 1024 or 2048 or 4096 or 8192 or 16384 or 32768) || directoryBytes is 0 or > 1 << 26)
        {
            return null;
        }

        var msf = new Msf(file, length, blockSize);
        uint directoryBlocks = (directoryBytes + blockSize - 1) / blockSize;
        byte[] map = msf.ReadBlocks([blockMapBlock], directoryBlocks * 4);
        uint[] directoryBlockList = [.. Enumerable.Range(0, (int)directoryBlocks).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(i * 4)))];
        byte[] directory = msf.ReadBlocks(directoryBlockList, directoryBytes);

        uint streamCount = BinaryPrimitives.ReadUInt32LittleEndian(directory);
        if (streamCount is 0 or > 1 << 20 || 4 + (streamCount * 4UL) > (ulong)directory.Length)
        {
            return null;
        }

        uint[] sizes = new uint[streamCount];
        uint[][] blocks = new uint[streamCount][];
        int at = 4 + (int)(streamCount * 4);
        for (int i = 0; i < streamCount; i++)
        {
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(4 + (i * 4)));
            sizes[i] = size == uint.MaxValue ? 0 : size;
            uint count = (sizes[i] + blockSize - 1) / blockSize;
            if (at + (count * 4L) > directory.Length)
            {
                return null;
            }

            blocks[i] = [.. Enumerable.Range(0, (int)count).Select(k => BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(at + (k * 4))))];
            at += (int)count * 4;
        }

        byte[] Stream(int index, long max = MaxStreamBytes) =>
            index < streamCount && sizes[index] <= max ? msf.ReadBlocks(blocks[index], sizes[index]) : [];

        // The PDB info stream: version, signature, age, GUID.
        byte[] info = Stream(InfoStream, 1 << 20);
        if (info.Length < 28)
        {
            return null;
        }

        uint age = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(8));
        var id = new Guid(info.AsSpan(12, 16));
        if (!withFunctions)
        {
            return new PdbFile(id, age, [], []);
        }

        byte[] dbi = Stream(DbiStream, 1 << 28);
        if (dbi.Length < 64 || BinaryPrimitives.ReadInt32LittleEndian(dbi) != -1)
        {
            return new PdbFile(id, age, [], []);
        }

        int records = BinaryPrimitives.ReadUInt16LittleEndian(dbi.AsSpan(20));
        int modulesSize = BinaryPrimitives.ReadInt32LittleEndian(dbi.AsSpan(24));
        List<(ushort, uint, uint, string)> procedures = [];
        long read = 0;
        foreach ((int stream, int size) in Modules(dbi.AsSpan(64, Math.Clamp(modulesSize, 0, dbi.Length - 64))))
        {
            if (stream < streamCount && size > 4 && (read += size) <= MaxModuleBytes)
            {
                byte[] symbols = Stream(stream);
                ReadProcedures(symbols.AsSpan(4, Math.Min(size, symbols.Length) - 4), procedures);
            }
        }

        return new PdbFile(id, age, Publics(Stream(records)), procedures);
    }

    // The DBI stream's list of the modules (object files) linked, each with the stream of its symbols and their size.
    private static List<(int Stream, int Size)> Modules(ReadOnlySpan<byte> list)
    {
        List<(int, int)> modules = [];
        int at = 0;
        while (at + 64 < list.Length)
        {
            ushort stream = BinaryPrimitives.ReadUInt16LittleEndian(list[(at + 34)..]);
            int size = BinaryPrimitives.ReadInt32LittleEndian(list[(at + 36)..]);
            if (stream != 0xFFFF)
            {
                modules.Add((stream, size));
            }

            // Two names follow, the module's and its object file's, each ended by a zero; entries are 4-byte aligned.
            int names = at + 64;
            int first = list[names..].IndexOf((byte)0);
            int second = first < 0 ? -1 : list[(names + first + 1)..].IndexOf((byte)0);
            if (second < 0)
            {
                break;
            }

            at = (names + first + 1 + second + 1 + 3) & ~3;
        }

        return modules;
    }

    // A module's procedure records: where each function starts, by section and offset, its size and its name.
    private static void ReadProcedures(ReadOnlySpan<byte> symbols, List<(ushort, uint, uint, string)> procedures)
    {
        int at = 0;
        while (at + 4 <= symbols.Length)
        {
            int length = BinaryPrimitives.ReadUInt16LittleEndian(symbols[at..]);
            ushort kind = BinaryPrimitives.ReadUInt16LittleEndian(symbols[(at + 2)..]);
            if (length < 2 || at + 2 + length > symbols.Length)
            {
                break;
            }

            if (ProcedureKinds.Contains(kind) && length >= 2 + 35 + 1)
            {
                ReadOnlySpan<byte> record = symbols.Slice(at + 4, length - 2);
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
                uint offset = BinaryPrimitives.ReadUInt32LittleEndian(record[28..]);
                ushort section = BinaryPrimitives.ReadUInt16LittleEndian(record[32..]);
                ReadOnlySpan<byte> name = record[35..];
                int end = name.IndexOf((byte)0);
                if (section != 0 && size != 0 && end is > 0 and <= MaxNameLength)
                {
                    procedures.Add((section, offset, size, Encoding.UTF8.GetString(name[..end])));
                }
            }

            at += 2 + length;
        }
    }

    // The symbol record stream holds every global record; the public symbols of code are what names functions.
    private static List<(ushort, uint, string)> Publics(byte[] stream)
    {
        List<(ushort, uint, string)> publics = [];
        int at = 0;
        while (at + 4 <= stream.Length)
        {
            int length = BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(at));
            ushort kind = BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(at + 2));
            if (length < 2 || at + 2 + length > stream.Length)
            {
                break;
            }

            if (kind == SPub32 && length >= 2 + 10 + 1)
            {
                ReadOnlySpan<byte> record = stream.AsSpan(at + 4, length - 2);
                uint flags = BinaryPrimitives.ReadUInt32LittleEndian(record);
                uint offset = BinaryPrimitives.ReadUInt32LittleEndian(record[4..]);
                ushort section = BinaryPrimitives.ReadUInt16LittleEndian(record[8..]);
                ReadOnlySpan<byte> name = record[10..];
                int end = name.IndexOf((byte)0);
                if ((flags & (PublicCode | PublicFunction)) != 0 && section != 0 && end is > 0 and <= MaxNameLength)
                {
                    publics.Add((section, offset, Encoding.UTF8.GetString(name[..end])));
                }
            }

            at += 2 + length;
        }

        return publics;
    }

    private sealed class Msf(SafeFileHandle file, long length, uint blockSize)
    {
        public byte[] ReadBlocks(uint[] blocks, uint size)
        {
            if (size > (ulong)blocks.Length * blockSize)
            {
                throw new ArgumentException("The stream is longer than its blocks.");
            }

            byte[] bytes = new byte[size];
            for (int i = 0; i < blocks.Length && i * (long)blockSize < size; i++)
            {
                long offset = blocks[i] * (long)blockSize;
                int count = (int)Math.Min(blockSize, size - (i * (long)blockSize));
                if (offset + count > length || RandomAccess.Read(file, bytes.AsSpan((int)(i * blockSize), count), offset) < count)
                {
                    throw new ArgumentException("A block is past the file's end.");
                }
            }

            return bytes;
        }
    }
}
