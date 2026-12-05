// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Dumps;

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

    /// <summary>An NT_PRSTATUS note of a 64-bit core: pr_cursig at 12, pr_pid at 32.</summary>
    private static byte[] Status(uint threadId, short signal)
    {
        var description = new byte[336];
        BinaryPrimitives.WriteInt16LittleEndian(description.AsSpan(12), signal);
        BinaryPrimitives.WriteUInt32LittleEndian(description.AsSpan(32), threadId);
        return Note(type: 1, description);
    }

    private static byte[] Note(uint type, byte[] description)
    {
        byte[] name = "CORE\0\0\0\0"u8.ToArray();
        var note = new byte[12 + name.Length + ((description.Length + 3) & ~3)];
        BinaryPrimitives.WriteUInt32LittleEndian(note, 5);
        BinaryPrimitives.WriteUInt32LittleEndian(note.AsSpan(4), (uint)description.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(note.AsSpan(8), type);
        name.CopyTo(note, 12);
        description.CopyTo(note, 12 + name.Length);
        return note;
    }

    /// <summary>A little-endian 64-bit ET_CORE file with one PT_LOAD header and one PT_NOTE segment.</summary>
    private static byte[] ElfCore(params byte[][] notes)
    {
        byte[] segment = [.. notes.SelectMany(n => n)];
        const int HeaderSize = 64, ProgramHeaderSize = 56;
        int notesOffset = HeaderSize + (2 * ProgramHeaderSize);
        var file = new byte[notesOffset + segment.Length];
        "\x7fELF"u8.CopyTo(file);
        file[4] = 2;
        file[5] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(16), 4);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(0x20), HeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x36), ProgramHeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x38), 2);

        Span<byte> load = file.AsSpan(HeaderSize, ProgramHeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(load, 1);

        Span<byte> note = file.AsSpan(HeaderSize + ProgramHeaderSize, ProgramHeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(note, 4);
        BinaryPrimitives.WriteUInt64LittleEndian(note[8..], (ulong)notesOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(note[32..], (ulong)segment.Length);
        segment.CopyTo(file, notesOffset);
        return file;
    }

    /// <summary>A minidump header and stream directory, with a thread list stream and optionally an exception stream.</summary>
    private static byte[] Minidump(bool withException)
    {
        int streams = withException ? 2 : 1;
        int directory = 32;
        int data = directory + (streams * 12);
        var file = new byte[data + 168];
        BinaryPrimitives.WriteUInt32LittleEndian(file, 0x504D444D);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), (uint)streams);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)directory);

        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(directory), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(directory + 4), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(directory + 8), (uint)data);
        if (withException)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(directory + 12), 6);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(directory + 16), 168);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(directory + 20), (uint)data);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(data), 0x1234);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(data + 8), ClrExceptionCode);
        }

        return file;
    }
}
