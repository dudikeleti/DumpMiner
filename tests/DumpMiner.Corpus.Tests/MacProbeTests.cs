// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Dumps;
using DumpMiner.Symbols;

namespace DumpMiner.Tests.Corpus;

public sealed class MacProbeTests
{
    [Fact]
    public void Probe()
    {
        string root = CorpusCase.CorpusDirectory!;
        string cache = Directory.CreateTempSubdirectory("probe-").FullName;
        var text = new StringBuilder();
        foreach (string dumpPath in Directory.EnumerateFiles(root, "*.dmp", SearchOption.AllDirectories).Where(p => !p.Contains(".mini.", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            text.AppendLine($"== {Path.GetRelativePath(root, dumpPath)}");
            var options = new DumpOpenOptions { Symbols = new SymbolStoreOptions { Offline = true, CacheDirectory = cache } };
            using (var session = DumpSession.Open(dumpPath, options, TestContext.Current.CancellationToken))
            {
                var runtime = session.Summary.Runtimes[0];
                text.AppendLine($"   summary coverage={runtime.ManagedHeapCoverage:R} walkable={runtime.ManagedHeapWalkable}");
            }

            int major = dumpPath.Contains("net10.0", StringComparison.Ordinal) ? 10 : 11;
            using OpenDump dump = OpenDump.Load(dumpPath, isNetFramework: false, verifyDacSignature: true, major);
            var heap = dump.Heap;
            (ulong Start, ulong End)[] objects = HeapCoverage.ObjectRanges(heap);
            var probed = HeapCoverage.MissingByProbing(dump.Runtime.DataTarget.DataReader.Read, objects, TestContext.Current.CancellationToken);
            var fileRanges = DumpFileRanges.Read(dumpPath);
            var indexed = fileRanges is null ? null : HeapCoverage.MissingFromRegions(dump.Runtime.DataTarget.DataReader.Read, fileRanges, objects, TestContext.Current.CancellationToken);
            text.AppendLine($"   canWalk={heap.CanWalkHeap} pageSize? objects={HeapCoverage.Length(objects)} probedMissing={HeapCoverage.Length(probed)} indexedMissing={(indexed is null ? "n/a" : HeapCoverage.Length(indexed))}");
            foreach (var (label, list) in new[] { ("probed", probed), ("indexed", indexed ?? []) })
            {
                foreach (var (start, end) in list.Take(12))
                {
                    var o = heap.FindPreviousObjectOnSegment(start, carefully: true);
                    var seg = heap.GetSegmentByAddress(start);
                    text.AppendLine($"   {label} {start:x}-{end:x} ({end - start} B) obj={o.Address:x} valid={o.IsValid} size={(o.IsValid ? o.Size : 0)} type={o.Type?.Name} ptrs={o.Type?.ContainsPointers} off={start - o.Address} segKind={seg?.Kind} seg={seg?.ObjectRange.Start:x}-{seg?.ObjectRange.End:x}");
                }
            }
        }

        Assert.Fail(text.ToString());
    }
}
