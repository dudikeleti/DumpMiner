// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Dumps;

public sealed class FolderDumpsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dumpminer-beside-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void The_dumps_beside_a_dump_are_found_by_their_first_bytes_oldest_first()
    {
        var start = new DateTime(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);
        string own = Write("step1.dmp", Minidump(), start);
        string core = Write("core.4242", ElfCore(), start.AddMinutes(10));
        string mac = Write("step2", MachOCore(), start.AddMinutes(5));
        Write("notes.txt", new byte[8192], start.AddMinutes(1));
        Write("app.so", Elf(type: 3), start.AddMinutes(2));
        Write("tiny.dmp", Minidump()[..64], start.AddMinutes(3));

        DumpFolder beside = FolderDumps.Beside(own);

        Assert.Equal(_folder, beside.Folder);
        Assert.Equal(own, beside.Dump.Path);
        Assert.Equal(new DateTimeOffset(start), beside.Dump.ModifiedAt);
        Assert.Equal([mac, core], beside.Dumps.Select(d => d.Path));
        Assert.Equal(new DateTimeOffset(start.AddMinutes(5)), beside.Dumps[0].ModifiedAt);
        Assert.Equal(8192, beside.Dumps[0].Bytes);
        Assert.False(beside.Truncated);
    }

    [Fact]
    public void More_dumps_than_are_listed_keep_those_written_nearest_the_dump()
    {
        var start = new DateTime(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < FolderDumps.MaxDumps + 5; i++)
        {
            Write($"old-{i:00}.dmp", Minidump(), start.AddHours(-1).AddSeconds(i));
        }

        string own = Write("now.dmp", Minidump(), start);
        string next = Write("next.dmp", Minidump(), start.AddMinutes(1));

        DumpFolder beside = FolderDumps.Beside(own);

        Assert.True(beside.Truncated);
        Assert.Equal(FolderDumps.MaxDumps, beside.Dumps.Count);
        Assert.Equal(next, beside.Dumps[^1].Path);
        Assert.DoesNotContain(beside.Dumps, d => d.Path.EndsWith("old-00.dmp", StringComparison.Ordinal));
    }

    [Fact]
    public void The_dumps_in_a_folder_are_listed_the_one_written_last_first()
    {
        var start = new DateTime(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);
        string first = Write("step1.dmp", Minidump(), start);
        string last = Write("core.4242", ElfCore(), start.AddMinutes(10));
        Write("notes.txt", new byte[8192], start.AddMinutes(20));
        Directory.CreateDirectory(Path.Combine(_folder, "inner"));
        File.WriteAllBytes(Path.Combine(_folder, "inner", "inner.dmp"), Minidump());

        DumpList list = FolderDumps.In(_folder);

        Assert.Equal(_folder, list.Folder);
        Assert.Equal([last, first], list.Dumps.Select(d => d.Path));
        Assert.False(list.Truncated);
    }

    [Fact]
    public void More_dumps_in_a_folder_than_are_listed_keep_those_written_last()
    {
        var start = new DateTime(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < FolderDumps.MaxDumps + 5; i++)
        {
            Write($"dump-{i:00}.dmp", Minidump(), start.AddSeconds(i));
        }

        DumpList list = FolderDumps.In(_folder);

        Assert.True(list.Truncated);
        Assert.Equal(FolderDumps.MaxDumps, list.Dumps.Count);
        Assert.EndsWith($"dump-{FolderDumps.MaxDumps + 4:00}.dmp", list.Dumps[0].Path, StringComparison.Ordinal);
        Assert.DoesNotContain(list.Dumps, d => d.Path.EndsWith("dump-04.dmp", StringComparison.Ordinal));
    }

    [Fact]
    public void A_folder_named_as_a_dump_is_said_to_be_a_folder()
    {
        ErrorDetail folder = FolderDumps.NotFound(_folder);
        ErrorDetail missing = FolderDumps.NotFound(Path.Combine(_folder, "missing.dmp"));

        Assert.Equal(ErrorCode.DumpNotFound, folder.Code);
        Assert.Equal($"This is a folder, not a dump: {_folder}", folder.Message);
        Assert.Equal("Name a dump file in it.", folder.Hint);
        Assert.Equal(ErrorCode.DumpNotFound, missing.Code);
        Assert.StartsWith("Dump not found: ", missing.Message, StringComparison.Ordinal);
        Assert.Null(missing.Hint);
    }

    [Fact]
    public void A_file_that_cannot_be_read_or_is_too_short_is_not_a_dump()
    {
        Assert.False(FolderDumps.IsDump(Path.Combine(_folder, "missing.dmp")));
        Assert.False(FolderDumps.IsDump(Write("short.dmp", Minidump()[..16], DateTime.UtcNow)));
        Assert.True(FolderDumps.IsDump(Write("full.dmp", Minidump(), DateTime.UtcNow)));
    }

    private string Write(string name, byte[] content, DateTime modified)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, content);
        File.SetLastWriteTimeUtc(path, modified);
        return path;
    }

    private static byte[] Minidump()
    {
        byte[] bytes = new byte[8192];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x504D_444D);
        return bytes;
    }

    private static byte[] ElfCore() => Elf(type: 4);

    // A 64-bit little-endian ELF file of the given e_type: 4 is a core, 3 a shared library.
    private static byte[] Elf(ushort type)
    {
        byte[] bytes = new byte[8192];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x464C_457F);
        bytes[4] = 2;
        bytes[5] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(16), type);
        return bytes;
    }

    private static byte[] MachOCore()
    {
        byte[] bytes = new byte[8192];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0xFEED_FACF);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 4);
        return bytes;
    }
}
