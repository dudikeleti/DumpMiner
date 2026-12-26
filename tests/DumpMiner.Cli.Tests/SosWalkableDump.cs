// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Cli;

public sealed partial class SosAgreementTests
{
    // Where the gap starts that the GC keeps, for a free object, after an allocation context that is full: one whose next
    // address to use is its limit. Every other context has its gap after the room that is left in it.
    private static HashSet<ulong> FullContexts(ClrRuntime runtime) =>
        [.. runtime.Threads.Select(static t => t.AllocationContext).Concat(runtime.Heap.SubHeaps.Select(static h => h.AllocationContext))
            .Where(static c => c.Start != 0 && c.Start == c.End).Select(static c => c.Start)];

    /// <summary>
    /// A dump whose heap SOS can walk. The ClrMD that dotnet-dump 10.0.750501 ships (4.2.747901) steps over the gap after
    /// an allocation context only while the context has room left. It reads the gap after a full one as an object whose
    /// method table is 0. dumpheap goes on from the next words that look like an object, which can be inside one: on a
    /// dump of profiler-rewritten-il-crash it left out 30 objects and listed 2 that are not there. verifyheap calls the gap
    /// a corrupt object. The commands that walk the heap without care, threadpool -wi, timerinfo, dumpasync and
    /// dumprequests, end the region there: where the timer queues lie after such a gap, timerinfo prints no timer at all.
    /// SOS gets a copy of such a dump with a free object in each gap, as the GC writes when it takes a context back.
    /// </summary>
    private sealed class WalkableDump : IDisposable
    {
        // A free object of no more than its method table and its length, and the header of the next object.
        private const int FillerBytes = 3 * sizeof(ulong);

        private readonly string? _folder;

        public WalkableDump(string dump)
        {
            DumpPath = dump;
            ulong[] gaps;
            ulong free;
            using (var session = DumpSession.Open(dump, new DumpOpenOptions { Symbols = new() { Offline = true } }, TestContext.Current.CancellationToken))
            {
                ClrHeap heap = session.Runtime!.Heap;
                gaps = [.. FullContexts(session.Runtime).Where(g => heap.GetSegmentByAddress(g)?.ObjectRange.Contains(g) == true)];
                free = heap.FreeType.MethodTable;
            }

            if (gaps.Length == 0)
            {
                return;
            }

            Fillers = gaps.Length;
            _folder = Directory.CreateTempSubdirectory("dumpminer-walkable-").FullName;
            DumpPath = Path.Combine(_folder, "dump.dmp");
            File.Copy(dump, DumpPath);
            foreach (ulong gap in gaps)
            {
                DumpMemory.Write(DumpPath, gap, free);
                DumpMemory.Write(DumpPath, gap + sizeof(ulong), 0);
            }
        }

        public string DumpPath { get; }

        /// <summary>How many free objects only SOS finds in the copy: ClrMD steps over them here.</summary>
        public int Fillers { get; }

        /// <summary>The report with the free objects that only SOS's copy of the dump has.</summary>
        public TypeReport WithFillers(TypeReport report)
        {
            ObjectTally free = report.AllObjects!.Free;
            return report with { AllObjects = report.AllObjects with { Free = new ObjectTally(free.Count + Fillers, free.Bytes + (Fillers * FillerBytes)) } };
        }

        public void Dispose()
        {
            if (_folder is not null)
            {
                Directory.Delete(_folder, recursive: true);
            }
        }
    }
}
