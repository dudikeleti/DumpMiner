// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Dumps;

/// <summary>
/// Reads which address ranges a dump file holds from the file's own index, without reading the memory. ClrMD lists the
/// held ranges only for ELF cores; its minidump regions describe the whole address space, not what was written.
/// </summary>
internal static class DumpFileRanges
{
    private const uint MinidumpSignature = 0x504D_444D; // "MDMP"
    private const uint MemoryListStream = 5;
    private const uint Memory64ListStream = 9;
    private const uint MachOMagic64 = 0xFEED_FACF;
    private const uint MachOCore = 4;
    private const uint SegmentCommand64 = 0x19;
    private const int RangesPerRead = 4096;
    private const uint MaxMachOCommandBytes = 128 * 1024 * 1024;

    /// <summary>
    /// The ranges a Windows minidump or a 64-bit Mach-O core holds, or <see langword="null"/> for any other format or a
    /// file whose index cannot be read.
    /// </summary>
    public static List<(ulong Start, ulong End)>? Read(string path)
    {
        using SafeFileHandle file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Read(file);
    }

    internal static List<(ulong Start, ulong End)>? Read(SafeFileHandle file)
    {
        Span<byte> header = stackalloc byte[32];
        if (!TryRead(file, 0, header))
        {
            return null;
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(header) switch
        {
            MinidumpSignature => Minidump(file, header),
            MachOMagic64 when BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) == MachOCore => MachO(file, header),
            _ => null,
        };
    }

    private static List<(ulong Start, ulong End)>? Minidump(SafeFileHandle file, ReadOnlySpan<byte> header)
    {
        uint streams = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        uint directory = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        if (streams > (RandomAccess.GetLength(file) - directory) / 12)
        {
            return null;
        }

        var ranges = new List<(ulong Start, ulong End)>();
        Span<byte> entry = stackalloc byte[16];
        for (uint i = 0; i < streams; i++)
        {
            if (!TryRead(file, directory + (12L * i), entry[..12]))
            {
                return null;
            }

            uint type = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            long rva = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            bool read = type switch
            {
                MemoryListStream => TryRead(file, rva, entry[..4])
                    && ReadDescriptors(file, rva + 4, BinaryPrimitives.ReadUInt32LittleEndian(entry), size - 4L, ranges, Descriptor32),
                Memory64ListStream => TryRead(file, rva, entry)
                    && ReadDescriptors(file, rva + 16, BinaryPrimitives.ReadUInt64LittleEndian(entry), size - 16L, ranges, Descriptor64),
                _ => true,
            };
            if (!read)
            {
                return null;
            }
        }

        return ranges;
    }

    /// <summary>MINIDUMP_MEMORY_DESCRIPTOR: start, 32-bit size, file offset.</summary>
    private static ulong Descriptor32(ReadOnlySpan<byte> descriptor) => BinaryPrimitives.ReadUInt32LittleEndian(descriptor[8..]);

    /// <summary>MINIDUMP_MEMORY_DESCRIPTOR64: start, 64-bit size; the data follows the list in order.</summary>
    private static ulong Descriptor64(ReadOnlySpan<byte> descriptor) => BinaryPrimitives.ReadUInt64LittleEndian(descriptor[8..]);

    private static bool ReadDescriptors(SafeFileHandle file, long offset, ulong count, long listBytes, List<(ulong Start, ulong End)> ranges, Func<ReadOnlySpan<byte>, ulong> size)
    {
        if (listBytes < 0 || count > (ulong)listBytes / 16)
        {
            return false;
        }

        byte[] buffer = new byte[16 * (int)Math.Min(count, RangesPerRead)];
        for (ulong done = 0; done < count;)
        {
            int batch = (int)Math.Min(count - done, RangesPerRead);
            Span<byte> descriptors = buffer.AsSpan(0, 16 * batch);
            if (!TryRead(file, offset + (16L * (long)done), descriptors))
            {
                return false;
            }

            for (int i = 0; i < batch; i++)
            {
                ReadOnlySpan<byte> descriptor = descriptors.Slice(16 * i, 16);
                Add(ranges, BinaryPrimitives.ReadUInt64LittleEndian(descriptor), size(descriptor));
            }

            done += (ulong)batch;
        }

        return true;
    }

    private static List<(ulong Start, ulong End)>? MachO(SafeFileHandle file, ReadOnlySpan<byte> header)
    {
        uint commands = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
        uint commandBytes = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
        if (commandBytes > MaxMachOCommandBytes || commandBytes > RandomAccess.GetLength(file) - header.Length)
        {
            return null;
        }

        byte[] buffer = new byte[commandBytes];
        if (!TryRead(file, header.Length, buffer))
        {
            return null;
        }

        var ranges = new List<(ulong Start, ulong End)>();
        ReadOnlySpan<byte> rest = buffer;
        for (uint i = 0; i < commands; i++)
        {
            if (rest.Length < 8)
            {
                return null;
            }

            uint length = BinaryPrimitives.ReadUInt32LittleEndian(rest[4..]);
            if (length < 8 || length > rest.Length)
            {
                return null;
            }

            // segment_command_64 (72 bytes): cmd, cmdsize, segname[16], vmaddr, vmsize, fileoff, filesize, ...; the
            // part of a segment past filesize is not in the file.
            if (BinaryPrimitives.ReadUInt32LittleEndian(rest) == SegmentCommand64 && length >= 72)
            {
                ulong address = BinaryPrimitives.ReadUInt64LittleEndian(rest[24..]);
                ulong vmSize = BinaryPrimitives.ReadUInt64LittleEndian(rest[32..]);
                Add(ranges, address, Math.Min(vmSize, BinaryPrimitives.ReadUInt64LittleEndian(rest[48..])));
            }

            rest = rest[(int)length..];
        }

        return ranges;
    }

    private static void Add(List<(ulong Start, ulong End)> ranges, ulong start, ulong size)
    {
        if (size > 0 && size <= ulong.MaxValue - start)
        {
            ranges.Add((start, start + size));
        }
    }

    private static bool TryRead(SafeFileHandle file, long offset, Span<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            int read = RandomAccess.Read(file, buffer, offset);
            if (read <= 0)
            {
                return false;
            }

            buffer = buffer[read..];
            offset += read;
        }

        return true;
    }
}
