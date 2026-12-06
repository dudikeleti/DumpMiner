// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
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
    public void A_minidump_names_the_thread_of_its_exception_record()
    {
        byte[] dump = Minidump(withException: true);

        Assert.Equal(new CrashRecord(CrashRecordKind.Exception, 0x1234, ClrExceptionCode), CrashRecord.ReadMinidump(new MemoryStream(dump)));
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

    /// <summary>A minidump with a thread list stream and optionally an exception stream.</summary>
    private static byte[] Minidump(bool withException)
    {
        byte[] exception = new byte[168];
        BinaryPrimitives.WriteUInt32LittleEndian(exception, 0x1234);
        BinaryPrimitives.WriteUInt32LittleEndian(exception.AsSpan(8), ClrExceptionCode);
        return withException ? DumpFiles.Minidump((3, new byte[4]), (6, exception)) : DumpFiles.Minidump((3, new byte[4]));
    }
}
