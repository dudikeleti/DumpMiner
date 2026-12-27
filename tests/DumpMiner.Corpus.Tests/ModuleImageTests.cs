// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

public sealed class ModuleImageTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    // The memory that the runtime allocates belongs to no module, so no module's image can reach into it. The runtime
    // on Linux maps assemblies as their files are as well, and then puts other memory right behind them.
    [Theory]
    [MemberData(nameof(Cases))]
    public void No_module_reaches_into_what_the_runtime_allocated(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = Assert.IsType<ClrRuntime>(session.Runtime);
        MemoryRange[] allocated =
        [
            .. runtime.Heap.Segments.Select(static s => s.ObjectRange),
            .. runtime.EnumerateClrNativeHeaps().Select(static h => h.MemoryRange),
        ];
        (string File, MemoryRange Range)[] modules =
        [
            .. session.Target.EnumerateModules().Select(m => (m.FileName, new MemoryRange(m.ImageBase, m.ImageBase + ModuleImage.Size(m, session.Target.DataReader, session.MemoryMap)))),
        ];

        Assert.NotEmpty(allocated);
        Assert.Empty(modules.SelectMany(m => allocated.Where(a => a.Start < m.Range.End && m.Range.Start < a.End).Select(a => $"{m.File} {m.Range} reaches into {a}")));
    }

    // Where the dump lacks memory of a module, its file has it. An assembly that the runtime mapped as its file is has it at
    // the same offset, also when the runtime runs the code of another copy, laid out by the assembly's sections.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Memory_of_an_assembly_mapped_as_its_file_is_comes_from_the_same_place_of_the_file(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        Assert.SkipUnless(session.MemoryMap is { Source: MemoryMapKind.ElfCore }, $"{id}: only the runtime on Linux maps an assembly as its file is.");
        DacProcess dac = Assert.IsType<DacProcess>(session.Dac);
        byte[] fromDump = new byte[64];
        byte[] fromFile = new byte[64];
        int compared = 0;
        foreach (MapRegion mapping in session.MemoryMap!.Regions.Where(static r => r is { Backing: RegionBacking.Mapped, File: { } file } && file.EndsWith(".dll", StringComparison.Ordinal) && File.Exists(file)))
        {
            using FileStream file = File.OpenRead(mapping.File!);
            // The mapping of a whole file, up to the end of its last page.
            if (mapping.Range.Start != mapping.AllocationBase || mapping.Range.Length != (((ulong)file.Length + session.MemoryMap.PageSize - 1) / session.MemoryMap.PageSize * session.MemoryMap.PageSize))
            {
                continue;
            }

            for (long offset = file.Length / 16; offset < file.Length - fromFile.Length; offset += file.Length / 16)
            {
                file.Position = offset;
                file.ReadExactly(fromFile);
                Assert.True(dac.Read(mapping.Range.Start + (ulong)offset, fromDump) == fromDump.Length && fromDump.AsSpan().SequenceEqual(fromFile), $"{mapping.File}+0x{offset:x} at {mapping.Range.Start + (ulong)offset:x} is not what the file has there.");
                compared++;
            }
        }

        Assert.NotEqual(0, compared);
    }

    // Where the program or .NET is in a folder with a symbolic link in its path, createdump names the first page of an
    // assembly by that path, as the runtime does, and the rest of it by the path of the file, as the kernel does.
    [Theory]
    [MemberData(nameof(Minidumps))]
    public void An_assembly_that_the_dump_gives_two_names_is_one_module(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only createdump on Linux gives an assembly two names.");
        (CorpusCase corpusCase, DumpVariant variant) = CorpusCase.LoadVariant(id);
        string folder = Directory.CreateTempSubdirectory("dumpminer-names-").FullName;
        try
        {
            string copy = Path.Combine(folder, "dump.dmp");
            File.Copy(variant.Path, copy);
            int renamed = NameStartsOtherwise(copy);

            Assert.NotEqual(0, renamed);
            Assert.Equal(Modules(variant.Path), Modules(copy));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        (ulong Start, long Size, string File)[] Modules(string dump)
        {
            using var session = DumpSession.Open(dump, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
            return [.. session.Target.EnumerateModules().Select(static m => (m.ImageBase, m.ImageSize, Path.GetFileName(m.FileName)))];
        }
    }

    public static TheoryData<string> Minidumps => [.. CorpusCase.CrashVariantIds().Where(static id => id.Data is not { } name || !name.StartsWith("crash-", StringComparison.Ordinal) || name.StartsWith("crash-programs-debug.", StringComparison.Ordinal))];

    // Names the folder of each first page that is all that is mapped there of an assembly by another case.
    private static int NameStartsOtherwise(string dump)
    {
        const int FileTable = 0x46494C45;
        using FileStream file = File.Open(dump, FileMode.Open, FileAccess.ReadWrite);
        byte[] header = Read(0, 64);
        byte[] segments = Read((long)BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(32)), 56);
        Assert.Equal(4U, BinaryPrimitives.ReadUInt32LittleEndian(segments));
        long notesAt = (long)BinaryPrimitives.ReadUInt64LittleEndian(segments.AsSpan(8));
        byte[] notes = Read(notesAt, (int)BinaryPrimitives.ReadUInt64LittleEndian(segments.AsSpan(32)));
        int note = 0;
        while (BinaryPrimitives.ReadInt32LittleEndian(notes.AsSpan(note + 8)) != FileTable)
        {
            note += 12 + Aligned(note, 0) + Aligned(note, 4);
        }

        int table = note + 12 + Aligned(note, 0);
        int count = (int)BinaryPrimitives.ReadUInt64LittleEndian(notes.AsSpan(table));
        ulong pageSize = BinaryPrimitives.ReadUInt64LittleEndian(notes.AsSpan(table + 8));
        int name = table + 16 + (24 * count);
        int renamed = 0;
        for (int i = 0; i < count; i++)
        {
            int length = notes.AsSpan(name).IndexOf((byte)0);
            ReadOnlySpan<byte> entry = notes.AsSpan(table + 16 + (24 * i));
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]) - BinaryPrimitives.ReadUInt64LittleEndian(entry);
            if (size == pageSize && BinaryPrimitives.ReadUInt64LittleEndian(entry[16..]) == 0 && Encoding.UTF8.GetString(notes, name, length).EndsWith(".dll", StringComparison.Ordinal))
            {
                file.Position = notesAt + name + 1;
                file.WriteByte((byte)(notes[name + 1] ^ 0x20));
                renamed++;
            }

            name += length + 1;
        }

        return renamed;

        int Aligned(int at, int field) => (BinaryPrimitives.ReadInt32LittleEndian(notes.AsSpan(at + field)) + 3) & ~3;

        byte[] Read(long at, int length)
        {
            byte[] bytes = new byte[length];
            file.Position = at;
            file.ReadExactly(bytes);
            return bytes;
        }
    }
}
