// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;

namespace DumpMiner.Tests;

/// <summary>
/// Changes a copy of a dump, for what no program can be made to hold or no dump to lack: a Linux core or a Windows minidump.
/// </summary>
internal static class DumpMemory
{
    private const uint ThreadList = 3;
    private const uint MemoryList = 5;
    private const uint FullMemoryList = 9;
    private const uint Load = 1;
    private const uint Note = 4;

    /// <summary>
    /// Changes the process's memory. A core has it in its PT_LOAD segments; a minidump in the ranges of its memory list or
    /// full memory list.
    /// </summary>
    public static void Write(string path, ulong address, ulong value)
    {
        using FileStream file = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        long at = (IsMinidump(file) ? MinidumpOffset(file, address) : CoreOffset(file, address))
            ?? throw new InvalidOperationException($"The dump holds no memory at 0x{address:x}.");
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        file.Position = at;
        file.Write(bytes);
    }

    /// <summary>
    /// What each range of a minidump that has an address holds there, to tell what a dump says from what is read of it. A dump
    /// of a process that ran on while it was written can have two versions of one place.
    /// </summary>
    public static string Copies(string path, ulong address)
    {
        using FileStream file = File.OpenRead(path);
        return IsMinidump(file)
            ? string.Join(", ", MinidumpRanges(file).Where(r => Holds(r, address)).ToList()
                .Select(r => $"0x{BinaryPrimitives.ReadUInt64LittleEndian(Read(file, r.Offset + (long)(address - r.Start), sizeof(ulong))):x} in {r.Size:N0} bytes from 0x{r.Start:x}"))
            : "no minidump";
    }

    /// <summary>Lets a part of the process's memory read as zeros, as the parts of a file that a copy left out do.</summary>
    public static void Zero(string path, ulong start, ulong end)
    {
        using FileStream file = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        byte[] zeros = new byte[end - start];
        long? Offset(ulong address) => IsMinidump(file) ? MinidumpOffset(file, address) : CoreOffset(file, address);
        for (ulong address = start; address < end;)
        {
            // A page is next to each other in the file, unless a range of the dump starts or ends in it.
            ulong page = Math.Min(end, (address & ~0xFFFUL) + 0x1000);
            long at = Offset(address) ?? throw new InvalidOperationException($"The dump holds no memory at 0x{address:x}.");
            ulong length = Offset(page - sizeof(ulong)) == at + (long)(page - address) - sizeof(ulong) ? page - address : sizeof(ulong);
            file.Position = at;
            file.Write(zeros, 0, (int)length);
            address += length;
        }
    }

    /// <summary>Gives a file that the process had loaded another name of the same length, wherever the dump names it.</summary>
    public static void Rename(string path, string name, string other)
    {
        using FileStream file = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        (byte[] From, byte[] To)[] encoded = [.. ((Encoding[])[Encoding.Unicode, Encoding.UTF8]).Select(e => (e.GetBytes(name), e.GetBytes(other)))];
        byte[] part = new byte[1 << 20];
        int kept = encoded.Max(static e => e.From.Length) - 1;
        for (long start = 0; start < file.Length; start += part.Length - kept)
        {
            file.Position = start;
            Span<byte> read = part.AsSpan(0, file.ReadAtLeast(part, part.Length, throwOnEndOfStream: false));
            foreach ((byte[] from, byte[] to) in encoded)
            {
                for (int at = 0; read[at..].IndexOf(from) is >= 0 and var found; at += to.Length)
                {
                    at += found;
                    file.Position = start + at;
                    file.Write(to);
                }
            }
        }
    }

    /// <summary>
    /// Lists a thread under an ID that no thread has, so that the dump has no registers for the thread. A minidump lists the
    /// threads in a stream; a core has a note with each one's ID and registers (NT_PRSTATUS).
    /// </summary>
    public static void HideThread(string path, uint osThreadId)
    {
        using FileStream file = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        long at = (IsMinidump(file) ? MinidumpThreadIds(file) : CoreThreadIds(file)).First(id => BinaryPrimitives.ReadUInt32LittleEndian(Read(file, id, sizeof(uint))) == osThreadId);
        file.Position = at;
        file.Write([0xFE, 0xFF, 0xFF, 0x7F]);
    }

    /// <summary>
    /// Lets a thread of an x64 Linux core run other code: that at <paramref name="instruction"/>, with the stack pointer and the
    /// registers that a method keeps for its caller (rbx, rbp and r12 to r15) as given, and nothing in the others.
    /// </summary>
    public static void MoveThread(string path, uint osThreadId, ulong instruction, ulong stackPointer, (ulong Rbx, ulong Rbp, ulong R12, ulong R13, ulong R14, ulong R15) kept)
    {
        using FileStream file = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        long id = CoreThreadIds(file).First(id => BinaryPrimitives.ReadUInt32LittleEndian(Read(file, id, sizeof(uint))) == osThreadId);

        // In the order of the kernel's user_regs_struct, 80 bytes after the ID, up to the instruction pointer.
        ulong[] registers = [kept.R15, kept.R14, kept.R13, kept.R12, kept.Rbp, kept.Rbx, 0, 0, 0, 0, 0, 0, 0, 0, 0, ulong.MaxValue, instruction];
        file.Position = id + 80;
        foreach (ulong register in registers)
        {
            file.Write(BitConverter.GetBytes(register));
        }

        // The code segment and the flags stand between.
        file.Position += 2 * sizeof(ulong);
        file.Write(BitConverter.GetBytes(stackPointer));
    }

    /// <summary>
    /// Takes memory out of a Linux core: each of its PT_LOAD segments becomes those parts of it that are left, in a new table
    /// of program headers at the end of the file.
    /// </summary>
    public static void Hide(string path, IEnumerable<(ulong Start, ulong End)> ranges)
    {
        const int EntrySize = 56;
        (ulong Start, ulong End)[] hidden = [.. ranges.Order()];
        using FileStream file = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        byte[] header = Read(file, 0, 64);
        long programHeaders = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(32));
        List<byte[]> entries = [];
        for (int i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(56)); i++)
        {
            byte[] entry = Read(file, programHeaders + (i * EntrySize), EntrySize);
            ulong start = BinaryPrimitives.ReadUInt64LittleEndian(entry.AsSpan(16));
            ulong end = start + BinaryPrimitives.ReadUInt64LittleEndian(entry.AsSpan(32));
            foreach ((ulong from, ulong to) in BinaryPrimitives.ReadUInt32LittleEndian(entry) == Load ? hidden.Where(h => h.Start < end && h.End > start) : [])
            {
                if (from > start)
                {
                    entries.Add(Part(entry, start, from));
                }

                start = Math.Max(start, to);
            }

            if (start < end || BinaryPrimitives.ReadUInt32LittleEndian(entry) != Load)
            {
                entries.Add(Part(entry, start, end));
            }
        }

        file.Position = file.Length;
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(32), file.Position);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(56), checked((ushort)entries.Count));
        entries.ForEach(e => file.Write(e));
        file.Position = 0;
        file.Write(header);

        static byte[] Part(byte[] entry, ulong start, ulong end)
        {
            byte[] part = [.. entry];
            ulong skipped = start - BinaryPrimitives.ReadUInt64LittleEndian(entry.AsSpan(16));
            BinaryPrimitives.WriteUInt64LittleEndian(part.AsSpan(8), BinaryPrimitives.ReadUInt64LittleEndian(entry.AsSpan(8)) + skipped);
            BinaryPrimitives.WriteUInt64LittleEndian(part.AsSpan(16), start);
            BinaryPrimitives.WriteUInt64LittleEndian(part.AsSpan(32), end - start);
            if (skipped > 0 || end - start < BinaryPrimitives.ReadUInt64LittleEndian(entry.AsSpan(32)))
            {
                BinaryPrimitives.WriteUInt64LittleEndian(part.AsSpan(40), end - start);
            }

            return part;
        }
    }

    private static bool IsMinidump(FileStream file) => BinaryPrimitives.ReadUInt32LittleEndian(Read(file, 0, sizeof(uint))) == 0x504d444d;

    private static byte[] Read(FileStream file, long offset, int length)
    {
        byte[] bytes = new byte[length];
        file.Position = offset;
        file.ReadExactly(bytes);
        return bytes;
    }

    // Where the ID of each thread is in the file: first in each entry of 48 bytes.
    private static IEnumerable<long> MinidumpThreadIds(FileStream file)
    {
        long list = Streams(file).First(static s => s.Type == ThreadList).Offset;
        uint threads = BinaryPrimitives.ReadUInt32LittleEndian(Read(file, list, sizeof(uint)));
        return Enumerable.Range(0, (int)threads).Select(t => list + sizeof(uint) + (t * 48L));
    }

    // Where the ID of each thread is in the file: 32 bytes into the status that a note of type 1 holds.
    private static IEnumerable<long> CoreThreadIds(FileStream file)
    {
        foreach ((_, long offset, _, long size) in Segments(file).Where(static s => s.Type == Note))
        {
            for (long note = offset; note < offset + size;)
            {
                byte[] header = Read(file, note, 12);
                long description = note + header.Length + Aligned(BinaryPrimitives.ReadUInt32LittleEndian(header));
                if (BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8)) == 1)
                {
                    yield return description + 32;
                }

                note = description + Aligned(BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)));
            }
        }

        static long Aligned(uint length) => (length + 3L) & ~3L;
    }

    private static long? CoreOffset(FileStream file, ulong address)
    {
        foreach ((_, long offset, ulong start, long size) in Segments(file).Where(static s => s.Type == Load))
        {
            if (address >= start && address + sizeof(ulong) <= start + (ulong)size)
            {
                return offset + (long)(address - start);
            }
        }

        return null;
    }

    private static IEnumerable<(uint Type, long Offset, ulong Start, long Size)> Segments(FileStream file)
    {
        byte[] header = Read(file, 0, 64);
        long programHeaders = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(32));
        int entrySize = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(54));
        int entries = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(56));
        for (int i = 0; i < entries; i++)
        {
            byte[] entry = Read(file, programHeaders + (i * entrySize), 56);
            yield return (
                BinaryPrimitives.ReadUInt32LittleEndian(entry),
                BinaryPrimitives.ReadInt64LittleEndian(entry.AsSpan(8)),
                BinaryPrimitives.ReadUInt64LittleEndian(entry.AsSpan(16)),
                BinaryPrimitives.ReadInt64LittleEndian(entry.AsSpan(32)));
        }
    }

    private static IEnumerable<(uint Type, long Offset)> Streams(FileStream file)
    {
        byte[] header = Read(file, 0, 16);
        uint streams = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
        uint directory = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
        for (uint i = 0; i < streams; i++)
        {
            byte[] entry = Read(file, directory + (i * 12), 12);
            yield return (BinaryPrimitives.ReadUInt32LittleEndian(entry), BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(8)));
        }
    }

    private static long? MinidumpOffset(FileStream file, ulong address) =>
        MinidumpRanges(file).Where(r => Holds(r, address)).Select(r => (long?)(r.Offset + (long)(address - r.Start))).FirstOrDefault();

    private static bool Holds((ulong Start, ulong Size, long Offset) range, ulong address) => address >= range.Start && address + sizeof(ulong) <= range.Start + range.Size;

    private static IEnumerable<(ulong Start, ulong Size, long Offset)> MinidumpRanges(FileStream file)
    {
        foreach ((uint type, long offset) in Streams(file))
        {
            if (type == FullMemoryList)
            {
                byte[] header = Read(file, offset, 16);
                ulong ranges = BinaryPrimitives.ReadUInt64LittleEndian(header);
                long data = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(8));
                for (ulong r = 0; r < ranges; r++)
                {
                    byte[] range = Read(file, offset + 16 + ((long)r * 16), 16);
                    ulong size = BinaryPrimitives.ReadUInt64LittleEndian(range.AsSpan(8));
                    yield return (BinaryPrimitives.ReadUInt64LittleEndian(range), size, data);
                    data += (long)size;
                }
            }
            else if (type == MemoryList)
            {
                uint ranges = BinaryPrimitives.ReadUInt32LittleEndian(Read(file, offset, sizeof(uint)));
                for (uint r = 0; r < ranges; r++)
                {
                    byte[] range = Read(file, offset + sizeof(uint) + (r * 16L), 16);
                    yield return (BinaryPrimitives.ReadUInt64LittleEndian(range), BinaryPrimitives.ReadUInt32LittleEndian(range.AsSpan(8)), BinaryPrimitives.ReadUInt32LittleEndian(range.AsSpan(12)));
                }
            }
        }
    }
}
