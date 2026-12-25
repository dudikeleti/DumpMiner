// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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
        using OpenDump dump = corpusCase.Open();
        ClrRuntime runtime = dump.Runtime;
        DumpMemoryMap? map = DumpMemoryMap.Read(corpusCase.DumpPath);
        MemoryRange[] allocated =
        [
            .. runtime.Heap.Segments.Select(static s => s.ObjectRange),
            .. runtime.EnumerateClrNativeHeaps().Select(static h => h.MemoryRange),
        ];
        (string File, MemoryRange Range)[] modules =
        [
            .. runtime.DataTarget.EnumerateModules().Select(m => (m.FileName, new MemoryRange(m.ImageBase, m.ImageBase + ModuleImage.Size(m, runtime.DataTarget.DataReader, map)))),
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
}
