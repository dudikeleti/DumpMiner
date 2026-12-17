// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Native;

/// <summary>
/// A module file on disk read as the loader lays it out in memory: offset 0 is where the module's lowest mapping
/// starts, so an address of the dumped process minus the module's base is an offset here.
/// </summary>
internal abstract class LoadedImageFile : IDisposable
{
    private readonly SafeFileHandle _file;

    private protected LoadedImageFile(SafeFileHandle file) => _file = file;

    /// <summary>Gets the file's path.</summary>
    public string Path { get; private set; } = string.Empty;

    /// <summary>Opens the PE or ELF file at <paramref name="path"/>; null when it is neither, or cannot be read.</summary>
    public static LoadedImageFile? Open(string path)
    {
        SafeFileHandle file;
        try
        {
            file = File.OpenHandle(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        try
        {
            Span<byte> magic = stackalloc byte[4];
            LoadedImageFile? image = RandomAccess.Read(file, magic, 0) < 4 ? null
                : magic.SequenceEqual("\u007fELF"u8) ? ElfImageFile.Open(file)
                : magic[..2].SequenceEqual("MZ"u8) ? PeImageFile.Open(file, path)
                : null;
            if (image is null)
            {
                file.Dispose();
                return null;
            }

            image.Path = path;
            return image;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            file.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Reads the bytes the module holds at <paramref name="offset"/> from its base; past a section's or segment's data
    /// in the file, its memory is zeros. Returns the number of bytes read, 0 outside the module.
    /// </summary>
    public abstract int Read(ulong offset, Span<byte> buffer);

    public void Dispose() => _file.Dispose();

    private protected int ReadFile(long fileOffset, Span<byte> buffer) => buffer.IsEmpty ? 0 : RandomAccess.Read(_file, buffer, fileOffset);

    private sealed class PeImageFile(SafeFileHandle file, PEHeaders headers) : LoadedImageFile(file)
    {
        public static PeImageFile? Open(SafeFileHandle file, string path)
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var headers = new PEHeaders(stream);
            return headers.PEHeader is null ? null : new PeImageFile(file, headers);
        }

        public override int Read(ulong offset, Span<byte> buffer)
        {
            if (offset > int.MaxValue)
            {
                return 0;
            }

            int rva = (int)offset;
            if (rva < headers.PEHeader!.SizeOfHeaders)
            {
                return ReadFile(rva, buffer[..Math.Min(buffer.Length, headers.PEHeader.SizeOfHeaders - rva)]);
            }

            foreach (SectionHeader section in headers.SectionHeaders)
            {
                int within = rva - section.VirtualAddress;
                int size = Math.Max(section.VirtualSize, section.SizeOfRawData);
                if (within >= 0 && within < size)
                {
                    int length = Math.Min(buffer.Length, size - within);
                    int fromFile = Math.Clamp(section.SizeOfRawData - within, 0, length);
                    int read = ReadFile(section.PointerToRawData + (long)within, buffer[..fromFile]);
                    buffer[read..length].Clear();
                    return length;
                }
            }

            return 0;
        }
    }

    private sealed class ElfImageFile(SafeFileHandle file, ElfImageFile.Segment[] segments, ulong lowestAddress) : LoadedImageFile(file)
    {
        private const uint PtLoad = 1;
        private const ulong PageSize = 0x1000;

        public static ElfImageFile? Open(SafeFileHandle file)
        {
            Span<byte> header = stackalloc byte[64];
            // ELFCLASS64, little-endian: the only kind DumpMiner unwinds.
            if (RandomAccess.Read(file, header, 0) < 64 || header[4] != 2 || header[5] != 1)
            {
                return null;
            }

            ulong programHeaders = BinaryPrimitives.ReadUInt64LittleEndian(header[32..]);
            int entrySize = BinaryPrimitives.ReadUInt16LittleEndian(header[54..]);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(header[56..]);
            if (entrySize < 56 || count is 0 or > 4096 || programHeaders > long.MaxValue)
            {
                return null;
            }

            byte[] table = new byte[entrySize * count];
            if (RandomAccess.Read(file, table, (long)programHeaders) < table.Length)
            {
                return null;
            }

            List<Segment> segments = [];
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> entry = table.AsSpan(i * entrySize, entrySize);
                if (BinaryPrimitives.ReadUInt32LittleEndian(entry) == PtLoad)
                {
                    segments.Add(new Segment(
                        Offset: BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]),
                        Address: BinaryPrimitives.ReadUInt64LittleEndian(entry[16..]),
                        FileSize: BinaryPrimitives.ReadUInt64LittleEndian(entry[32..]),
                        MemorySize: BinaryPrimitives.ReadUInt64LittleEndian(entry[40..])));
                }
            }

            return segments.Count == 0 ? null : new ElfImageFile(file, [.. segments], segments.Min(s => s.Address) & ~(PageSize - 1));
        }

        public override int Read(ulong offset, Span<byte> buffer)
        {
            ulong address = lowestAddress + offset;
            foreach (Segment segment in segments)
            {
                ulong within = address - segment.Address;
                if (address >= segment.Address && within < segment.MemorySize)
                {
                    int length = (int)Math.Min((ulong)buffer.Length, segment.MemorySize - within);
                    int fromFile = (int)Math.Min((ulong)length, segment.FileSize > within ? segment.FileSize - within : 0);
                    int read = fromFile == 0 ? 0 : ReadFile(checked((long)(segment.Offset + within)), buffer[..fromFile]);
                    buffer[read..length].Clear();
                    return length;
                }
            }

            return 0;
        }

        internal readonly record struct Segment(ulong Offset, ulong Address, ulong FileSize, ulong MemorySize);
    }
}
