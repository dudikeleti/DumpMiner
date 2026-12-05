// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;

namespace DumpMiner.Dumps;

/// <summary>What a dump file says about the crash it was written for.</summary>
internal enum CrashRecordKind
{
    /// <summary>
    /// The format does not say, or the file could not be read: Mach-O cores, 32-bit ELF cores, and minidumps without
    /// an exception record, which include the crash dumps the .NET runtime writes on Windows.
    /// </summary>
    Unknown,

    /// <summary>An ELF core in which no thread has a pending signal: the dump of a running process.</summary>
    None,

    /// <summary>An ELF core in which a thread has a pending signal, the one that ended the process.</summary>
    Signal,

    /// <summary>
    /// A minidump with an exception record. A tool may write one for a first-chance exception or a breakpoint, so it
    /// says what was raised on the thread, not that the process was ending.
    /// </summary>
    Exception,
}

/// <summary>The thread a dump was written for, as the dump file records it.</summary>
/// <param name="Kind">What the record is.</param>
/// <param name="OSThreadId">The OS ID of the thread; 0 when there is none.</param>
/// <param name="Code">The signal number or the exception code; 0 when there is none.</param>
internal sealed record CrashRecord(CrashRecordKind Kind, uint OSThreadId = 0, uint Code = 0)
{
    private const uint ElfMagic = 0x464C457F;
    private const uint MinidumpMagic = 0x504D444D;
    private const ushort ElfCore = 4;
    private const uint ProgramNotes = 4;
    private const uint ProcessStatusNote = 1;
    private const uint ExceptionStream = 6;
    private const int ProgramHeaderSize = 56;

    // Bounds for damaged or hostile files: a core's notes take a few kilobytes per thread, and a minidump has a few
    // dozen streams.
    private const int MaxNotesBytes = 64 << 20;
    private const int MaxStreams = 4096;

    public static readonly CrashRecord Unknown = new(CrashRecordKind.Unknown);

    public static readonly CrashRecord None = new(CrashRecordKind.None);

    /// <summary>Reads the record of the dump at <paramref name="dumpPath"/>.</summary>
    public static CrashRecord Read(string dumpPath)
    {
        try
        {
            using FileStream file = File.OpenRead(dumpPath);
            Span<byte> magic = stackalloc byte[4];
            file.ReadExactly(magic);
            file.Position = 0;
            return BinaryPrimitives.ReadUInt32LittleEndian(magic) switch
            {
                ElfMagic => ReadElf(file),
                MinidumpMagic => ReadMinidump(file),
                _ => Unknown,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Unknown;
        }
    }

    /// <summary>
    /// The thread whose status note has a pending signal; only little-endian 64-bit cores are read. A core is a dump of
    /// a running process only when its notes were read in full, held thread status notes, and none had a signal.
    /// </summary>
    internal static CrashRecord ReadElf(Stream file)
    {
        Span<byte> header = stackalloc byte[64];
        file.ReadExactly(header);
        if (header[4] != 2 || header[5] != 1 || BinaryPrimitives.ReadUInt16LittleEndian(header[16..]) != ElfCore ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[0x36..]) != ProgramHeaderSize)
        {
            return Unknown;
        }

        int headerCount = BinaryPrimitives.ReadUInt16LittleEndian(header[0x38..]);
        byte[] headers = Read(file, BinaryPrimitives.ReadUInt64LittleEndian(header[0x20..]), ProgramHeaderSize * headerCount);
        int statusNotes = 0;
        for (int i = 0; i < headerCount; i++)
        {
            ReadOnlySpan<byte> programHeader = headers.AsSpan(i * ProgramHeaderSize, ProgramHeaderSize);
            if (BinaryPrimitives.ReadUInt32LittleEndian(programHeader) != ProgramNotes)
            {
                continue;
            }

            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(programHeader[32..]);
            if (size > MaxNotesBytes)
            {
                return Unknown;
            }

            byte[] notes = Read(file, BinaryPrimitives.ReadUInt64LittleEndian(programHeader[8..]), (int)size);
            if (!TryFindSignalledThread(notes, ref statusNotes, out CrashRecord? record))
            {
                return Unknown;
            }

            if (record is not null)
            {
                return record;
            }
        }

        return statusNotes > 0 ? None : Unknown;
    }

    /// <summary>The thread and code of the minidump's exception record.</summary>
    internal static CrashRecord ReadMinidump(Stream file)
    {
        Span<byte> header = stackalloc byte[16];
        file.ReadExactly(header);
        int streamCount = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(header[8..]), MaxStreams);
        byte[] directory = Read(file, BinaryPrimitives.ReadUInt32LittleEndian(header[12..]), streamCount * 12);
        for (int i = 0; i < streamCount; i++)
        {
            ReadOnlySpan<byte> entry = directory.AsSpan(i * 12, 12);
            if (BinaryPrimitives.ReadUInt32LittleEndian(entry) != ExceptionStream || BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]) < 12)
            {
                continue;
            }

            ReadOnlySpan<byte> stream = Read(file, BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]), 12);
            return new CrashRecord(CrashRecordKind.Exception, BinaryPrimitives.ReadUInt32LittleEndian(stream), BinaryPrimitives.ReadUInt32LittleEndian(stream[8..]));
        }

        return Unknown;
    }

    /// <summary>Walks a note segment; false when a note runs past its end.</summary>
    private static bool TryFindSignalledThread(ReadOnlySpan<byte> notes, ref int statusNotes, out CrashRecord? record)
    {
        // elf_prstatus on 64-bit: pr_cursig is a short at 12, pr_pid (the thread's ID) an int at 32.
        record = null;
        while (notes.Length >= 12)
        {
            uint nameSize = BinaryPrimitives.ReadUInt32LittleEndian(notes);
            uint descriptionSize = BinaryPrimitives.ReadUInt32LittleEndian(notes[4..]);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(notes[8..]);
            ulong descriptionStart = 12 + Align4(nameSize);
            if (descriptionStart + descriptionSize > (ulong)notes.Length)
            {
                return false;
            }

            ReadOnlySpan<byte> description = notes.Slice((int)descriptionStart, (int)descriptionSize);
            if (type == ProcessStatusNote && description.Length >= 36)
            {
                statusNotes++;
                if (BinaryPrimitives.ReadInt16LittleEndian(description[12..]) is var signal and > 0)
                {
                    record = new CrashRecord(CrashRecordKind.Signal, BinaryPrimitives.ReadUInt32LittleEndian(description[32..]), (uint)signal);
                    return true;
                }
            }

            ulong next = descriptionStart + Align4(descriptionSize);
            notes = next < (ulong)notes.Length ? notes[(int)next..] : [];
        }

        return true;
    }

    private static ulong Align4(uint size) => (size + 3UL) & ~3UL;

    private static byte[] Read(Stream file, ulong offset, int count)
    {
        if (offset > (ulong)file.Length || (ulong)count > (ulong)file.Length - offset)
        {
            throw new EndOfStreamException("The dump is shorter than its headers say.");
        }

        var buffer = new byte[count];
        file.Position = (long)offset;
        file.ReadExactly(buffer);
        return buffer;
    }
}
