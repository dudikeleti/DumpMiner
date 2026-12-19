// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Symbols;

namespace DumpMiner.Tests.Corpus;

/// <summary>Every corpus dump was written with the heap, so a heap walk must see every object and reference in it.</summary>
public sealed class HeapCoverageTests : IDisposable
{
    private readonly string _cache = Directory.CreateTempSubdirectory("dumpminer-cache-").FullName;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public void Dispose() => Directory.Delete(_cache, recursive: true);

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_dump_written_with_the_heap_holds_every_object_and_reference(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        var options = new DumpOpenOptions { Symbols = new SymbolStoreOptions { Offline = true, CacheDirectory = _cache } };
        RuntimeSummary runtime;
        using (var session = DumpSession.Open(corpusCase.DumpPath, options, TestContext.Current.CancellationToken))
        {
            runtime = Assert.Single(session.Summary.Runtimes);
        }

        // Minidumps and Mach-O cores are measured against the file's own index, ELF cores against ClrMD's regions;
        // reading every page must give the same answer.
        Assert.Equal(OperatingSystem.IsLinux(), DumpMemoryMap.Read(corpusCase.DumpPath)?.SavedRanges is null);
        using OpenDump dump = corpusCase.Open();
        (ulong Start, ulong End)[] objects = HeapCoverage.ObjectRanges(dump.Heap);
        var missing = HeapCoverage.MissingByProbing(dump.Runtime.DataTarget.DataReader.Read, objects, TestContext.Current.CancellationToken);
        ulong total = HeapCoverage.Length(objects);
        string holes = $"{HeapCoverage.Length(missing)} of {total} bytes missing: {string.Join(", ", missing.Select(m => $"{m.Start:x}-{m.End:x} in {dump.Heap.GetObjectType(dump.Heap.FindPreviousObjectOnSegment(m.Start).Address)?.DisplayName}"))}";

        Assert.True(total > 0);
        Assert.True(runtime.ManagedHeapWalkable == true, holes);
        Assert.Equal(HeapCoverage.Ratio(total - HeapCoverage.Length(missing), total), runtime.ManagedHeapCoverage);

        // macOS leaves never-touched pages out of its dumps; the other systems' heap dumps hold every page.
        if (!OperatingSystem.IsMacOS())
        {
            Assert.True(runtime.ManagedHeapCoverage == 1, holes);
        }
    }
}
