// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Analysis;
using DumpMiner.Native;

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

    // MINIDUMP_EXCEPTION_STREAM: ThreadId, alignment, then MINIDUMP_EXCEPTION, laid out as the 64-bit EXCEPTION_RECORD
    // that Windows saves on the stack of the thread it dispatches the exception on: ExceptionCode, ExceptionFlags,
    // ExceptionRecord, ExceptionAddress, NumberParameters, alignment, ExceptionInformation[15].
    private const int RecordOffset = 8;
    private const int ExceptionAddressOffset = 16;
    private const int ParameterCountOffset = 24;
    private const int ParametersOffset = 32;
    private const int MaxParameters = 15;

    /// <summary>The size of a 64-bit <c>EXCEPTION_RECORD</c>.</summary>
    internal const int ExceptionRecordSize = ParametersOffset + (MaxParameters * 8);

    // After the record, the stream locates the thread's CONTEXT at the exception: its size, then its file offset.
    private const int ContextLocationOffset = RecordOffset + ExceptionRecordSize;
    private const int ExceptionStreamSize = ContextLocationOffset + 8;

    // STATUS_ACCESS_VIOLATION and STATUS_IN_PAGE_ERROR: parameter 0 says how the memory was accessed, parameter 1 where.
    private const uint AccessViolation = 0xc0000005;
    private const uint InPageError = 0xc0000006;

    // siginfo_t on 64-bit Linux: si_signo, si_errno, si_code, padding, then the union, whose first field for a fault is
    // si_addr.
    private const int SignalInfoCode = 8;
    private const int SignalInfoAddress = 16;

    /// <summary>The bytes of a 64-bit Linux <c>siginfo_t</c> that are read: up to and with <c>si_addr</c>.</summary>
    internal const int SignalInfoSize = 24;

    // si_code of a signal the kernel raised without a fault address, as for a general protection fault, which an access
    // through an address no process can use raises: the address is not recorded.
    private const int SignalFromKernel = 0x80;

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

    /// <summary>How the faulting instruction accessed <see cref="FaultAddress"/>, which a minidump's access violation or in-page error records, and so does the page fault error code that a Linux signal frame saves; null otherwise.</summary>
    public FaultAccess? Access { get; init; }

    /// <summary>
    /// The address of the instruction that raised it: a minidump's exception address, or a Linux core's si_addr of a
    /// <c>SIGILL</c> or <c>SIGFPE</c> that the kernel raised. Null when the record does not give one, as for a
    /// <c>SIGSEGV</c>, whose instruction only the thread's registers in its signal frame show.
    /// </summary>
    public ulong? InstructionAddress { get; init; }

    /// <summary>A Windows exception's parameters, which say more of some exceptions, such as a fail-fast's reason; empty for a signal.</summary>
    public IReadOnlyList<ulong> Parameters { get; init; } = [];

    /// <summary>The registers of the thread where the exception was raised, as a minidump's exception stream records them, which a debugger's <c>.ecxr</c> shows; null otherwise.</summary>
    public X64Registers? Registers { get; init; }

    /// <summary>Whether both records say the same: the parameters element by element, the registers as the same read.</summary>
    public bool Equals(CrashRecord? other) =>
        other is not null && Kind == other.Kind && OSThreadId == other.OSThreadId && Code == other.Code && SignalCode == other.SignalCode
        && FaultAddress == other.FaultAddress && Access == other.Access && InstructionAddress == other.InstructionAddress
        && Parameters.SequenceEqual(other.Parameters) && ReferenceEquals(Registers, other.Registers);

    public override int GetHashCode() => HashCode.Combine(Kind, OSThreadId, Code, SignalCode, FaultAddress, Access, InstructionAddress);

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
            int count = (int)Math.Clamp(Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]), available), RecordOffset + 4, ExceptionStreamSize);
            byte[] stream = Read(file, offset, count);
            CrashRecord record = FromExceptionRecord(BinaryPrimitives.ReadUInt32LittleEndian(stream), stream.AsSpan(RecordOffset));
            return stream.Length < ExceptionStreamSize ? record : record with
            {
                Registers = ReadContext(file, BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(ContextLocationOffset + 4)), BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(ContextLocationOffset))),
            };
        }

        return Unknown;
    }

    /// <summary>
    /// The record of a 64-bit <c>EXCEPTION_RECORD</c>, as a minidump's exception stream holds it after the thread's ID and
    /// Windows saves it on the thread's stack when it dispatches the exception; at least the code must have been read.
    /// </summary>
    internal static CrashRecord FromExceptionRecord(uint osThreadId, ReadOnlySpan<byte> exception)
    {
        uint code = BinaryPrimitives.ReadUInt32LittleEndian(exception);
        var record = new CrashRecord(CrashRecordKind.Exception, osThreadId, code);
        if (exception.Length < ParametersOffset)
        {
            return record;
        }

        ulong instruction = BinaryPrimitives.ReadUInt64LittleEndian(exception[ExceptionAddressOffset..]);
        int count = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(exception[ParameterCountOffset..]), MaxParameters);
        count = Math.Min(count, (exception.Length - ParametersOffset) / 8);
        var parameters = new ulong[count];
        for (int i = 0; i < count; i++)
        {
            parameters[i] = BinaryPrimitives.ReadUInt64LittleEndian(exception[(ParametersOffset + (i * 8))..]);
        }

        // A thread that called a null pointer failed at address 0 itself; for any other exception, 0 says that no address was recorded.
        bool ranNull = code == AccessViolation && parameters is [_, 0, ..];
        record = record with { InstructionAddress = instruction == 0 && !ranNull ? null : instruction, Parameters = parameters };
        if (code is not (AccessViolation or InPageError) || count < 2)
        {
            return record;
        }

        FaultAccess access = parameters[0] switch
        {
            0 => FaultAccess.Read,
            1 => FaultAccess.Write,
            8 => FaultAccess.Execute,
            _ => FaultAccess.Unknown,
        };
        return record with
        {
            Access = access == FaultAccess.Unknown ? null : access,
            FaultAddress = parameters[1],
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
    internal static CrashRecord WithSignalInfo(CrashRecord record, ReadOnlySpan<byte> info)
    {
        int code = BinaryPrimitives.ReadInt32LittleEndian(info[SignalInfoCode..]);
        record = record with { SignalCode = code };

        // Only a signal the kernel raised for a fault has an address; a process that sends one puts its own ID there,
        // and the kernel puts 0 there for a fault it records no address of.
        if (code is <= 0 or >= SignalFromKernel)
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

    /// <summary>The x64 registers of the CONTEXT at <paramref name="offset"/>; null when it is not one, or not all in the file.</summary>
    private static X64Registers? ReadContext(Stream file, ulong offset, uint size)
    {
        if (size < SavedContext.ContextSize || offset > (ulong)file.Length || SavedContext.ContextSize > (ulong)file.Length - offset)
        {
            return null;
        }

        return SavedContext.FromContext(Read(file, offset, SavedContext.ContextSize));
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
