// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using DumpMiner.Symbols;

namespace DumpMiner.Tests.Corpus;

/// <summary>Every corpus dump was written with the heap, so rules may rule a problem out only if the measure says so.</summary>
public sealed class HeapCoverageTests : IDisposable
{
    private readonly string _cache = Directory.CreateTempSubdirectory("dumpminer-cache-").FullName;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public void Dispose() => Directory.Delete(_cache, recursive: true);

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_dump_written_with_the_heap_holds_all_of_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        var options = new DumpOpenOptions { Symbols = new SymbolStoreOptions { Offline = true, CacheDirectory = _cache } };
        double? coverage;
        using (var session = DumpSession.Open(corpusCase.DumpPath, options, TestContext.Current.CancellationToken))
        {
            coverage = Assert.Single(session.Summary.Runtimes).ManagedHeapCoverage;
        }

        // The measure may use the dump's memory regions; reading every page must give the same answer.
        using OpenDump dump = corpusCase.Open();
        ReadMemory read = dump.Runtime.DataTarget.DataReader.Read;
        var missing = new List<string>();
        ulong total = 0, held = 0;
        foreach (var segment in dump.Heap.Segments)
        {
            (ulong Start, ulong End) range = (segment.ObjectRange.Start, segment.ObjectRange.End);
            ulong inSegment = HeapCoverage.HeldByProbing(read, [range], TestContext.Current.CancellationToken);
            total += range.End - range.Start;
            held += inSegment;
            if (inSegment < range.End - range.Start)
            {
                missing.Add($"{segment.Kind} segment {range.Start:x}-{range.End:x} (committed to {segment.CommittedMemory.End:x}): {range.End - range.Start - inSegment} bytes missing");
            }
        }

        Assert.True(total > 0);
        Assert.True(coverage == 1 && held == total, $"Coverage {coverage}, probing {held} of {total} bytes. {string.Join("; ", missing)}");
    }
}
