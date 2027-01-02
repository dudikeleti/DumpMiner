// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>What is done for damaged dumps, in those that are not damaged: nothing is read elsewhere than the dump has it, and nothing counts as lost.</summary>
public sealed class LibraryRepairsTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids(static c => !c.IsNetFramework);

    public static TheoryData<string> CasesOfAllRuntimes => CorpusCase.Ids();

    /// <summary>What is read elsewhere than the dump has it can be wrong, and then the dump seems to lack what it has.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_dump_that_is_not_damaged_is_read_as_it_is(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.All(corpusCase.Variants.Select(static v => v.Path).Prepend(corpusCase.DumpPath), dump =>
        {
            using var session = DumpSession.Open(dump, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
            Assert.Null(LibraryRepairs.Find(session.Runtime!, TestContext.Current.CancellationToken));
        });
    }

    [Theory]
    [MemberData(nameof(CasesOfAllRuntimes))]
    public void Nothing_of_a_whole_dump_counts_as_lost(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        ClrHeap heap = runtime.Heap;

        Assert.False(BasicTypeTable.LacksLibrary(runtime));
        Assert.Equal(0, FieldRecords.LostModules(runtime));
        Assert.Empty(runtime.EnumerateModules().Where(FieldRecords.LacksTypes).Select(static m => m.Name));
        Assert.False(DacProcess.LacksLoaderHeaps(runtime));
        Assert.False(DacProcess.LacksSegments(heap));
        Assert.False(DacProcess.LacksHandles(runtime));
        Assert.False(FinalizationQueues.IsLost(heap));
        Assert.DoesNotContain(runtime.Threads, ThreadWalk.IsLost);

        var graph = new HeapGraph(runtime, TestContext.Current.CancellationToken, session: session);
        Assert.DoesNotContain(heap.EnumerateObjects(), o => o.Type is null || graph.GetObject(o.Address).Type != o.Type);
        Assert.Equal(heap.EnumerateFinalizableObjects().Select(static o => o.Address), FinalizationQueues.Registered(heap).Select(static o => o.Address));
        Assert.Equal(heap.EnumerateFinalizerRoots().Select(static r => r.Object.Address), FinalizationQueues.Ready(heap).Select(static o => o.Address));
    }
}
