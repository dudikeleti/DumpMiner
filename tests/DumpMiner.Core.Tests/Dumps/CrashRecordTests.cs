// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Tests.TestSupport;
using static DumpMiner.Tests.TestSupport.DumpFiles;

namespace DumpMiner.Tests.Dumps;

public sealed class CrashRecordTests
{
    private const uint ClrExceptionCode = 0xE0434352;

    [Fact]
    public void An_elf_core_names_the_thread_with_a_pending_signal()
    {
        byte[] core = ElfCore(Status(threadId: 921, signal: 0), Note(type: 6, new byte[368]), Status(threadId: 931, signal: 6), Status(threadId: 932, signal: 0));

        Assert.Equal(new CrashRecord(CrashRecordKind.Signal, 931, 6), CrashRecord.ReadElf(new MemoryStream(core)));
    }

    [Fact]
    public void An_elf_core_without_a_pending_signal_is_a_dump_of_a_running_process()
    {
        byte[] core = ElfCore(Status(threadId: 921, signal: 0), Status(threadId: 922, signal: 0));

        Assert.Equal(CrashRecord.None, CrashRecord.ReadElf(new MemoryStream(core)));
    }

    [Fact]
    public void A_32_bit_elf_core_is_not_read()
    {
        byte[] core = ElfCore(Status(threadId: 931, signal: 6));
        core[4] = 1;

        Assert.Equal(CrashRecord.Unknown, CrashRecord.ReadElf(new MemoryStream(core)));
    }

    [Fact]
    public void A_note_that_runs_past_its_segment_makes_the_core_unreadable()
    {
        byte[] note = Status(threadId: 931, signal: 6);
        BinaryPrimitives.WriteUInt32LittleEndian(note.AsSpan(4), 1 << 20);

        Assert.Equal(CrashRecord.Unknown, CrashRecord.ReadElf(new MemoryStream(ElfCore(Status(threadId: 921, signal: 0), note))));
    }

    [Fact]
    public void An_elf_core_without_thread_status_notes_does_not_say()
    {
        Assert.Equal(CrashRecord.Unknown, CrashRecord.ReadElf(new MemoryStream(ElfCore(Note(type: 6, new byte[368])))));
    }

    [Fact]
    public void An_elf_core_with_an_unexpected_program_header_size_is_not_read()
    {
        byte[] core = ElfCore(Status(threadId: 931, signal: 6));
        BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(0x36), 64);

        Assert.Equal(CrashRecord.Unknown, CrashRecord.ReadElf(new MemoryStream(core)));
    }

    [Fact]
    public void A_fault_the_kernel_raised_without_an_address_records_none()
    {
        // A general protection fault, which an access through an address that no process can use raises, is SI_KERNEL
        // with si_addr 0: not a null pointer.
        byte[] core = ElfCore(Status(threadId: 931, signal: 11), SignalInfo(signal: 11, code: 0x80, address: 0));

        Assert.Equal(new CrashRecord(CrashRecordKind.Signal, 931, 11) { SignalCode = 0x80 }, CrashRecord.ReadElf(new MemoryStream(core)));
    }

    [Fact]
    public void A_minidump_names_the_thread_of_its_exception_record()
    {
        byte[] dump = Minidump(withException: true);

        Assert.Equal(new CrashRecord(CrashRecordKind.Exception, 0x1234, ClrExceptionCode), CrashRecord.ReadMinidump(new MemoryStream(dump)));
    }

    [Fact]
    public void An_elf_core_reads_the_fault_address_of_the_signal_the_kernel_raised()
    {
        byte[] core = ElfCore(Status(threadId: 921, signal: 0), Status(threadId: 931, signal: 11), Note(type: 2, new byte[512]), SignalInfo(signal: 11, code: 1, address: 0xc), Status(threadId: 932, signal: 0));

        Assert.Equal(new CrashRecord(CrashRecordKind.Signal, 931, 11) { SignalCode = 1, FaultAddress = 0xc }, CrashRecord.ReadElf(new MemoryStream(core)));
    }

    [Fact]
    public void An_elf_core_reads_the_fault_address_of_a_bus_error()
    {
        byte[] core = ElfCore(Status(threadId: 931, signal: 7), SignalInfo(signal: 7, code: 2, address: 0x7f4a371a3000));

        Assert.Equal(new CrashRecord(CrashRecordKind.Signal, 931, 7) { SignalCode = 2, FaultAddress = 0x7f4a371a3000 }, CrashRecord.ReadElf(new MemoryStream(core)));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void An_elf_core_reads_the_faulting_instruction_of_an_illegal_instruction_or_an_arithmetic_error(short signal)
    {
        byte[] core = ElfCore(Status(threadId: 931, signal: signal), SignalInfo(signal: signal, code: 1, address: 0x401000));

        Assert.Equal(new CrashRecord(CrashRecordKind.Signal, 931, (uint)signal) { SignalCode = 1, InstructionAddress = 0x401000 }, CrashRecord.ReadElf(new MemoryStream(core)));
    }

    [Theory]
    [InlineData(6, -6)]
    [InlineData(11, 0)]
    public void A_signal_that_a_process_sent_has_no_fault_address(short signal, int code)
    {
        // si_addr then holds the sender's process and user IDs.
        byte[] core = ElfCore(Status(threadId: 931, signal: signal), SignalInfo(signal: signal, code: code, address: 0x0000_03e8_0000_1234));

        Assert.Equal(new CrashRecord(CrashRecordKind.Signal, 931, (uint)signal) { SignalCode = code }, CrashRecord.ReadElf(new MemoryStream(core)));
    }

    [Fact]
    public void The_signal_information_of_another_thread_or_signal_is_not_read()
    {
        byte[] core = ElfCore(Status(threadId: 931, signal: 11), Status(threadId: 932, signal: 0), SignalInfo(signal: 11, code: 1, address: 0xc));
        byte[] otherSignal = ElfCore(Status(threadId: 931, signal: 11), SignalInfo(signal: 7, code: 1, address: 0xc));

        Assert.Equal(new CrashRecord(CrashRecordKind.Signal, 931, 11), CrashRecord.ReadElf(new MemoryStream(core)));
        Assert.Equal(new CrashRecord(CrashRecordKind.Signal, 931, 11), CrashRecord.ReadElf(new MemoryStream(otherSignal)));
    }

    [Fact]
    public void A_damaged_note_after_the_signalled_thread_keeps_its_record()
    {
        byte[] damaged = Note(type: 2, new byte[16]);
        BinaryPrimitives.WriteUInt32LittleEndian(damaged.AsSpan(4), 1 << 20);

        Assert.Equal(new CrashRecord(CrashRecordKind.Signal, 931, 11), CrashRecord.ReadElf(new MemoryStream(ElfCore(Status(threadId: 931, signal: 11), damaged))));
    }

    [Theory]
    [InlineData(0ul, FaultAccess.Read)]
    [InlineData(1ul, FaultAccess.Write)]
    [InlineData(8ul, FaultAccess.Execute)]
    public void A_minidump_reads_how_and_where_an_access_violation_accessed_memory(ulong how, FaultAccess access)
    {
        byte[] dump = DumpFiles.Minidump((3, new byte[4]), (6, Exception(0xc0000005, address: 0x7ffb_1234_5678, 2, how, 0x10)));

        Assert.Equal(
            new CrashRecord(CrashRecordKind.Exception, 0x1234, 0xc0000005) { InstructionAddress = 0x7ffb_1234_5678, FaultAddress = 0x10, Access = access, Parameters = [how, 0x10] },
            CrashRecord.ReadMinidump(new MemoryStream(dump)));
    }

    [Fact]
    public void A_minidump_reads_the_address_of_any_exception_and_the_parameters_only_of_an_access_violation()
    {
        byte[] breakpoint = DumpFiles.Minidump((6, Exception(0x80000003, address: 0x7ffb_0000_1000, 2, 1, 0x10)));
        byte[] unknownAccess = DumpFiles.Minidump((6, Exception(0xc0000006, address: 0x7ffb_0000_1000, 3, 5, 0x20, 0xc000009c)));
        byte[] oneParameter = DumpFiles.Minidump((6, Exception(0xc0000005, address: 0, 1, 1)));

        Assert.Equal(new CrashRecord(CrashRecordKind.Exception, 0x1234, 0x80000003) { InstructionAddress = 0x7ffb_0000_1000, Parameters = [1, 0x10] }, CrashRecord.ReadMinidump(new MemoryStream(breakpoint)));
        Assert.Equal(new CrashRecord(CrashRecordKind.Exception, 0x1234, 0xc0000006) { InstructionAddress = 0x7ffb_0000_1000, FaultAddress = 0x20, Parameters = [5, 0x20, 0xc000009c] }, CrashRecord.ReadMinidump(new MemoryStream(unknownAccess)));
        Assert.Equal(new CrashRecord(CrashRecordKind.Exception, 0x1234, 0xc0000005) { Parameters = [1] }, CrashRecord.ReadMinidump(new MemoryStream(oneParameter)));
    }

    [Fact]
    public void An_access_violation_at_address_0_ran_there()
    {
        byte[] calledNull = DumpFiles.Minidump((6, Exception(0xc0000005, address: 0, 2, 8, 0)));
        byte[] unknown = DumpFiles.Minidump((6, Exception(0xc0000005, address: 0, 2, 0, 0x10)));

        Assert.Equal(new CrashRecord(CrashRecordKind.Exception, 0x1234, 0xc0000005) { InstructionAddress = 0, FaultAddress = 0, Access = FaultAccess.Execute, Parameters = [8, 0] }, CrashRecord.ReadMinidump(new MemoryStream(calledNull)));
        Assert.Equal(new CrashRecord(CrashRecordKind.Exception, 0x1234, 0xc0000005) { FaultAddress = 0x10, Access = FaultAccess.Read, Parameters = [0, 0x10] }, CrashRecord.ReadMinidump(new MemoryStream(unknown)));
    }

    [Fact]
    public void A_short_exception_stream_gives_the_thread_and_the_code()
    {
        byte[] dump = DumpFiles.Minidump((6, Exception(0xc0000005, address: 0x7ffb_0000_1000, 2, 1, 0x10)[..24]));

        Assert.Equal(new CrashRecord(CrashRecordKind.Exception, 0x1234, 0xc0000005), CrashRecord.ReadMinidump(new MemoryStream(dump)));
    }

    [Fact]
    public void A_minidump_without_an_exception_record_does_not_say()
    {
        Assert.Equal(CrashRecord.Unknown, CrashRecord.ReadMinidump(new MemoryStream(Minidump(withException: false))));
    }

    [Fact]
    public void A_truncated_or_unknown_file_does_not_say()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, ElfCore(Status(threadId: 931, signal: 6))[..100]);
            Assert.Equal(CrashRecord.Unknown, CrashRecord.Read(path));

            File.WriteAllBytes(path, "not a dump"u8.ToArray());
            Assert.Equal(CrashRecord.Unknown, CrashRecord.Read(path));
        }
        finally
        {
            File.Delete(path);
        }

        Assert.Equal(CrashRecord.Unknown, CrashRecord.Read(path));
    }

    /// <summary>An NT_SIGINFO note: si_signo, si_errno, si_code, then si_addr at 16.</summary>
    private static byte[] SignalInfo(int signal, int code, ulong address)
    {
        byte[] info = new byte[128];
        BinaryPrimitives.WriteInt32LittleEndian(info, signal);
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(8), code);
        BinaryPrimitives.WriteUInt64LittleEndian(info.AsSpan(16), address);
        return Note(type: 0x5349_4749, info);
    }

    /// <summary>A MINIDUMP_EXCEPTION_STREAM of thread 0x1234: the code at 8, the address at 24, the parameter count at 32 and the parameters from 40.</summary>
    private static byte[] Exception(uint code, ulong address, uint count, params ulong[] parameters)
    {
        byte[] exception = new byte[168];
        BinaryPrimitives.WriteUInt32LittleEndian(exception, 0x1234);
        BinaryPrimitives.WriteUInt32LittleEndian(exception.AsSpan(8), code);
        BinaryPrimitives.WriteUInt64LittleEndian(exception.AsSpan(24), address);
        BinaryPrimitives.WriteUInt32LittleEndian(exception.AsSpan(32), count);
        for (int i = 0; i < parameters.Length; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(exception.AsSpan(40 + (8 * i)), parameters[i]);
        }

        return exception;
    }

    /// <summary>A minidump with a thread list stream and optionally an exception stream.</summary>
    private static byte[] Minidump(bool withException)
    {
        byte[] exception = new byte[168];
        BinaryPrimitives.WriteUInt32LittleEndian(exception, 0x1234);
        BinaryPrimitives.WriteUInt32LittleEndian(exception.AsSpan(8), ClrExceptionCode);
        return withException ? DumpFiles.Minidump((3, new byte[4]), (6, exception)) : DumpFiles.Minidump((3, new byte[4]));
    }
}
