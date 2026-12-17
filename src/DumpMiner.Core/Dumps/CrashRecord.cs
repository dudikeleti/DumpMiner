// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Analysis;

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
    private const uint ExceptionStream = 6;

    // MINIDUMP_EXCEPTION_STREAM: ThreadId, alignment, then MINIDUMP_EXCEPTION: ExceptionCode, ExceptionFlags,
    // ExceptionRecord, ExceptionAddress, NumberParameters, alignment, ExceptionInformation[15].
    private const int ExceptionCodeOffset = 8;
    private const int ExceptionAddressOffset = 24;
    private const int ParameterCountOffset = 32;
    private const int ParametersOffset = 40;
    private const int MaxParameters = 15;
    private const int ExceptionStreamSize = ParametersOffset + (MaxParameters * 8);

    // STATUS_ACCESS_VIOLATION and STATUS_IN_PAGE_ERROR: parameter 0 says how the memory was accessed, parameter 1 where.
    private const uint AccessViolation = 0xc0000005;
    private const uint InPageError = 0xc0000006;

    // siginfo_t on 64-bit Linux: si_signo, si_errno, si_code, padding, then the union, whose first field for a fault is
    // si_addr.
    private const int SignalInfoCode = 8;
    private const int SignalInfoAddress = 16;
    private const int SignalInfoSize = 24;

    // The signals whose si_addr is the address of the memory accessed, and those whose si_addr is the faulting instruction.
    private const uint SigIll = 4;
    private const uint SigBus = 7;
    private const uint SigFpe = 8;
    private const uint SigSegv = 11;

    // Bounds for damaged or hostile files: a core's notes take a few kilobytes per thread, and a minidump has a few
    // dozen streams.
    private const int MaxNotesBytes = 64 << 20;
    private const int MaxStreams = 4096;

    public static readonly CrashRecord Unknown = new(CrashRecordKind.Unknown);

    public static readonly CrashRecord None = new(CrashRecordKind.None);

    /// <summary>
    /// For a signal, why it was raised (si_code): above 0 when the kernel raised it for a fault, such as 1
    /// (<c>SEGV_MAPERR</c>, the address is not mapped) or 2 (<c>SEGV_ACCERR</c>, the access is not allowed); 0 or below
    /// when a process sent it, as <c>abort</c> does. Null when the core does not record it, and for a minidump.
    /// </summary>
    public int? SignalCode { get; init; }

    /// <summary>
    /// The address of the memory that the faulting instruction accessed: a Linux core's si_addr of a <c>SIGSEGV</c> or
    /// <c>SIGBUS</c> that the kernel raised, or a minidump's address of an access violation or an in-page error. Null when
    /// the record does not give one.
    /// </summary>
    public ulong? FaultAddress { get; init; }

    /// <summary>How the faulting instruction accessed <see cref="FaultAddress"/>, which only a minidump's access violation or in-page error records; null otherwise.</summary>
    public FaultAccess? Access { get; init; }

    /// <summary>
    /// The address of the instruction that raised it: a minidump's exception address, or a Linux core's si_addr of a
    /// <c>SIGILL</c> or <c>SIGFPE</c> that the kernel raised. Null when the record does not give one, as for a
    /// <c>SIGSEGV</c>, whose instruction only the thread's registers in its signal frame show.
    /// </summary>
    public ulong? InstructionAddress { get; init; }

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
                DumpFormat.ElfMagic => ReadElf(file),
                DumpFormat.MinidumpSignature => ReadMinidump(file),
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
        if (header[4] != 2 || header[5] != 1 || BinaryPrimitives.ReadUInt16LittleEndian(header[16..]) != DumpFormat.ElfCore ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[0x36..]) != DumpFormat.ElfProgramHeaderSize)
        {
            return Unknown;
        }

        int headerCount = BinaryPrimitives.ReadUInt16LittleEndian(header[0x38..]);
        byte[] headers = Read(file, BinaryPrimitives.ReadUInt64LittleEndian(header[0x20..]), DumpFormat.ElfProgramHeaderSize * headerCount);
        int statusNotes = 0;
        for (int i = 0; i < headerCount; i++)
        {
            ReadOnlySpan<byte> programHeader = headers.AsSpan(i * DumpFormat.ElfProgramHeaderSize, DumpFormat.ElfProgramHeaderSize);
            if (BinaryPrimitives.ReadUInt32LittleEndian(programHeader) != DumpFormat.ElfNote)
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

            // The thread and the code are read as before; the rest only as far as the stream and the file hold it.
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            long available = Math.Max(0, file.Length - offset);
            int count = (int)Math.Clamp(Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]), available), ExceptionCodeOffset + 4, ExceptionStreamSize);
            return Exception(Read(file, offset, count));
        }

        return Unknown;
    }

    /// <summary>The record of a minidump's exception stream, of which at least the thread and the code were read.</summary>
    private static CrashRecord Exception(ReadOnlySpan<byte> stream)
    {
        uint code = BinaryPrimitives.ReadUInt32LittleEndian(stream[ExceptionCodeOffset..]);
        var record = new CrashRecord(CrashRecordKind.Exception, BinaryPrimitives.ReadUInt32LittleEndian(stream), code);
        if (stream.Length < ParametersOffset)
        {
            return record;
        }

        ulong instruction = BinaryPrimitives.ReadUInt64LittleEndian(stream[ExceptionAddressOffset..]);
        record = record with { InstructionAddress = instruction == 0 ? null : instruction };
        uint parameters = Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(stream[ParameterCountOffset..]), MaxParameters);
        if (code is not (AccessViolation or InPageError) || parameters < 2 || stream.Length < ParametersOffset + 16)
        {
            return record;
        }

        FaultAccess access = BinaryPrimitives.ReadUInt64LittleEndian(stream[ParametersOffset..]) switch
        {
            0 => FaultAccess.Read,
            1 => FaultAccess.Write,
            8 => FaultAccess.Execute,
            _ => FaultAccess.Unknown,
        };
        return record with
        {
            Access = access == FaultAccess.Unknown ? null : access,
            FaultAddress = BinaryPrimitives.ReadUInt64LittleEndian(stream[(ParametersOffset + 8)..]),
        };
    }

    /// <summary>
    /// Walks a note segment; false when a note runs past its end. The siginfo_t of the signal follows the status note
    /// of the thread it ended, before the next thread's, as the kernel and the .NET runtime's createdump write them.
    /// </summary>
    private static bool TryFindSignalledThread(ReadOnlySpan<byte> notes, ref int statusNotes, out CrashRecord? record)
    {
        // elf_prstatus on 64-bit: pr_cursig is a short at 12.
        record = null;
        var reader = new ElfNoteReader(notes);
        while (reader.MoveNext())
        {
            ReadOnlySpan<byte> description = reader.Description;
            if (reader.Type == DumpFormat.NoteProcessStatus && description.Length >= DumpFormat.StatusThreadId + 4)
            {
                if (record is not null)
                {
                    return true;
                }

                statusNotes++;
                if (BinaryPrimitives.ReadInt16LittleEndian(description[12..]) is var signal and > 0)
                {
                    record = new CrashRecord(CrashRecordKind.Signal, BinaryPrimitives.ReadUInt32LittleEndian(description[DumpFormat.StatusThreadId..]), (uint)signal);
                }
            }
            else if (record is not null && reader.Type == DumpFormat.NoteSignalInfo && description.Length >= SignalInfoSize
                && BinaryPrimitives.ReadInt32LittleEndian(description) == record.Code)
            {
                record = WithSignalInfo(record, description);
                return true;
            }
        }

        return record is not null || !reader.Damaged;
    }

    /// <summary><paramref name="record"/> with what the signal's siginfo_t says.</summary>
    private static CrashRecord WithSignalInfo(CrashRecord record, ReadOnlySpan<byte> info)
    {
        int code = BinaryPrimitives.ReadInt32LittleEndian(info[SignalInfoCode..]);
        record = record with { SignalCode = code };

        // Only a signal the kernel raised for a fault has an address; a process that sends one puts its own ID there.
        if (code <= 0)
        {
            return record;
        }

        ulong address = BinaryPrimitives.ReadUInt64LittleEndian(info[SignalInfoAddress..]);
        return record.Code switch
        {
            SigSegv or SigBus => record with { FaultAddress = address },
            SigIll or SigFpe => record with { InstructionAddress = address },
            _ => record,
        };
    }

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
