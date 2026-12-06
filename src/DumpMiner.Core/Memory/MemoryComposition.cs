// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Memory;

/// <summary>Options for <see cref="MemoryComposition.Measure(DumpSession, MemoryOptions?, CancellationToken)"/>.</summary>
public sealed record MemoryOptions
{
    /// <summary>
    /// Whether to walk the managed heap to measure free space between objects. The walk reads every object header,
    /// which takes seconds on a heap of several gigabytes; without it, free space is reported as unknown.
    /// </summary>
    public bool MeasureFreeSpace { get; init; } = true;
}

/// <summary>Splits the committed memory a dump describes into categories that each count a byte once.</summary>
public static class MemoryComposition
{
    private const int CancellationInterval = 4096;
    private const ulong PageSize = 0x1000;

    /// <summary>Measures where the memory of <paramref name="session"/>'s process goes.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static MemoryReport Measure(DumpSession session, MemoryOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        return Measure(session.Summary, session.MemoryMap, session.Target, session.Runtime, options ?? new MemoryOptions(), cancellationToken).Report;
    }

    /// <summary>
    /// Measures the memory of a dump's process, and returns with the report the native memory nothing claims, or null
    /// when the dump cannot tell it apart.
    /// </summary>
    internal static (MemoryReport Report, AddressRanges? Unclaimed) Measure(
        DumpSummary summary, DumpMemoryMap? map, DataTarget target, ClrRuntime? runtime, MemoryOptions options, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var composer = new Composer(map, target, runtime, HeapState.Of(summary), cancellationToken);
        (IReadOnlyList<MemoryCategoryNode> categories, long walkMs) = composer.Compose(options.MeasureFreeSpace);
        var report = new MemoryReport
        {
            SchemaVersion = MemoryReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = summary,
            Status = composer.Reason is null ? AnalysisStatus.Complete : AnalysisStatus.Partial,
            ReasonCode = composer.Reason,
            Note = composer.Note,
            Source = composer.Source,
            Totals = composer.Totals,
            ProcessCounters = map?.Counters is { } c ? new ProcessMemoryCounters(c.PrivateBytes, c.WorkingSetBytes, c.VirtualBytes) : null,
            Categories = categories,
            Timing = new MemoryTiming { TotalMs = stopwatch.ElapsedMilliseconds, HeapWalkMs = walkMs },
        };
        return (report, composer.Unclaimed);
    }

    /// <summary>
    /// Claims committed memory for one category after another, in order of how specifically each knows its memory:
    /// the GC, the runtime's heaps, thread stacks, images, mapped files; what is left is native memory nothing claims.
    /// A claim takes only addresses the dump describes as committed that no earlier claim took, so the categories
    /// add up to the total by construction.
    /// </summary>
    private sealed class Composer
    {
        private readonly DumpMemoryMap? _map;
        private readonly DataTarget _target;
        private readonly ClrRuntime? _runtime;
        private readonly HeapState _heap;
        private readonly CancellationToken _cancellationToken;
        private readonly AddressRanges _committed;
        private AddressRanges _unclaimed;
        private List<ClrNativeHeapInfo>? _nativeHeaps;

        public Composer(DumpMemoryMap? map, DataTarget target, ClrRuntime? runtime, HeapState heap, CancellationToken cancellationToken)
        {
            _map = map;
            _target = target;
            _runtime = runtime;
            _heap = heap;
            _cancellationToken = cancellationToken;
            Source = map?.Source switch
            {
                MemoryMapSource.MinidumpMemoryInfo => MemoryMapKind.MinidumpMemoryInfo,
                MemoryMapSource.MinidumpSavedMemory => MemoryMapKind.MinidumpSavedMemory,
                MemoryMapSource.ElfCore => MemoryMapKind.ElfCore,
                MemoryMapSource.MachOCore => MemoryMapKind.MachOCore,
                _ => MemoryMapKind.None,
            };

            _committed = AddressRanges.From([.. Committed(Backing: null).Select(r => r.Range), .. MachOImages()]);
            _unclaimed = _committed;
            (Reason, Note) = Completeness();
        }

        public MemoryMapKind Source { get; }

        public OutcomeReason? Reason { get; }

        public string? Note { get; }

        /// <summary>What no category claimed, once <see cref="Compose"/> has run; null when the dump cannot tell it apart.</summary>
        public AddressRanges? Unclaimed => Complete ? _unclaimed : null;

        /// <summary>Whether the dump describes all committed memory, so every category can be measured.</summary>
        private bool Complete => Reason is null;

        /// <summary>Whether the dump describes the address space at all, even if the runtime's part cannot be told apart.</summary>
        private bool Described => Reason is null or OutcomeReason.NoRuntime;

        public MemoryTotals Totals => new()
        {
            CommittedBytes = Described ? _committed.Length : null,
            PrivateBytes = Described ? _committed.Subtract(Ranges(RegionBacking.Image).Union(Ranges(RegionBacking.Mapped))).Length : null,
            ReservedBytes = _map is { KnowsReserved: true } ? _map.Regions.Where(static r => !r.Committed).Aggregate(0UL, static (sum, r) => sum + r.Range.Length) : null,
            ResidentBytes = _map?.Counters?.WorkingSetBytes,
        };

        public (IReadOnlyList<MemoryCategoryNode> Categories, long WalkMs) Compose(bool measureFreeSpace)
        {
            var managed = ManagedHeap(measureFreeSpace, out long walkMs);
            List<MemoryCategoryNode> categories = [managed, Runtime(), Stacks(), Images(), Leaf(MemoryCategory.MappedFiles, Described ? Claim(Ranges(RegionBacking.Mapped)) : null)];
            categories.Add(Leaf(MemoryCategory.NativeUnclaimed, Complete ? _unclaimed.Length : null));
            return (Sorted(categories), walkMs);
        }

        private (OutcomeReason?, string?) Completeness()
        {
            if (_map is null || _map.Source == MemoryMapSource.MinidumpSavedMemory)
            {
                return (OutcomeReason.MemoryMapNotInDump,
                    "The dump does not describe the process's address space, only the memory it saved. To measure it, capture a dump that includes the heap, such as with dotnet-dump collect --type Full or procdump -ma.");
            }

            if (_runtime is null)
            {
                return (OutcomeReason.NoRuntime, "No .NET runtime in the dump could be opened, so the memory of the GC and the runtime cannot be told apart from other native memory.");
            }

            // Windows dumps list every region whether or not they saved it. ELF and Mach-O cores describe what they
            // saved, and dumps written without the heap leave out the process's private memory with it.
            if (_map.Source != MemoryMapSource.MinidumpMemoryInfo && _heap is not { Walkable: true } and not { Coverage: 1 })
            {
                return (OutcomeReason.MemoryNotInDump,
                    "The dump leaves out the process's private memory, such as the managed heap and native allocations, so only the managed heap's generations can be measured, from the runtime's own records. To measure the rest, capture a dump that includes the heap, such as with dotnet-dump collect --type Full or procdump -ma.");
            }

            return (null, null);
        }

        private MemoryCategoryNode ManagedHeap(bool measureFreeSpace, out long walkMs)
        {
            walkMs = 0;
            if (_runtime is null)
            {
                return Node(MemoryCategory.ManagedHeap, []);
            }

            ClrHeap heap = _runtime.Heap;
            var spaces = new Dictionary<MemoryCategory, List<AddressRange>>();
            var unused = new List<AddressRange>();
            foreach (ClrSegment segment in heap.Segments)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                foreach (var (category, range) in Spaces(segment))
                {
                    (spaces.TryGetValue(category, out var list) ? list : spaces[category] = []).Add(range);
                }

                unused.AddRange(AddressRanges.From([Range(segment.CommittedMemory)]).Subtract(AddressRanges.From([Range(segment.ObjectRange)])).Ranges);
            }

            Dictionary<MemoryCategory, ulong>? free = null;
            if (measureFreeSpace && _heap.Holds(HeapAccess.Objects))
            {
                var walk = Stopwatch.StartNew();
                free = FreeSpace(heap);
                walkMs = walk.ElapsedMilliseconds;
            }

            MemoryCategory[] order = [MemoryCategory.Gen0, MemoryCategory.Gen1, MemoryCategory.Gen2, MemoryCategory.LargeObjectHeap, MemoryCategory.PinnedObjectHeap, MemoryCategory.FrozenObjects];
            List<MemoryCategoryNode> children =
            [
                .. order.Select(c => Leaf(c, ClaimKnown(spaces.GetValueOrDefault(c) ?? []), freeBytes: free?.GetValueOrDefault(c))),
                Leaf(MemoryCategory.CommittedUnused, ClaimKnown(unused)),
                Leaf(MemoryCategory.FreeRegions, Complete ? Claim(NativeHeaps(IsFreeRegion)) : null),
                Leaf(MemoryCategory.Bookkeeping, Complete ? Claim(NativeHeaps(static h => h.Kind == NativeHeapKind.GCBookkeeping)) : null),
                Leaf(MemoryCategory.Handles, Complete ? Claim(NativeHeaps(static h => h.Kind == NativeHeapKind.HandleTable)) : null),
            ];
            ulong? totalFree = free is null ? null : free.Values.Aggregate(0UL, static (sum, b) => sum + b);
            return Node(MemoryCategory.ManagedHeap, children) with { FreeBytes = totalFree };
        }

        /// <summary>The object space of a segment, by generation; LOH, POH and frozen segments hold one space each.</summary>
        private static IEnumerable<(MemoryCategory, AddressRange)> Spaces(ClrSegment segment)
        {
            switch (segment.Kind)
            {
                case GCSegmentKind.Large:
                    yield return (MemoryCategory.LargeObjectHeap, Range(segment.ObjectRange));
                    break;
                case GCSegmentKind.Pinned:
                    yield return (MemoryCategory.PinnedObjectHeap, Range(segment.ObjectRange));
                    break;
                case GCSegmentKind.Frozen:
                    yield return (MemoryCategory.FrozenObjects, Range(segment.ObjectRange));
                    break;
                default:
                    yield return (MemoryCategory.Gen0, Range(segment.Generation0));
                    yield return (MemoryCategory.Gen1, Range(segment.Generation1));
                    yield return (MemoryCategory.Gen2, Range(segment.Generation2));
                    break;
            }
        }

        /// <summary>Free space between objects by object space, counting only bytes the dump describes.</summary>
        private Dictionary<MemoryCategory, ulong> FreeSpace(ClrHeap heap)
        {
            var free = new Dictionary<MemoryCategory, ulong>();
            int seen = 0;
            foreach (ClrSegment segment in heap.Segments)
            {
                var spaces = Spaces(segment).Where(static s => s.Item2.Length > 0).ToArray();
                int cursor = 0;
                foreach (ClrObject obj in segment.EnumerateObjects(carefully: true))
                {
                    if (++seen % CancellationInterval == 0)
                    {
                        _cancellationToken.ThrowIfCancellationRequested();
                    }

                    if (!obj.IsFree)
                    {
                        continue;
                    }

                    ulong described = _committed.Overlap(new(obj.Address, obj.Address + obj.Size), ref cursor);
                    if (described > 0 && Array.FindIndex(spaces, s => obj.Address >= s.Item2.Start && obj.Address < s.Item2.End) is var index and >= 0)
                    {
                        free[spaces[index].Item1] = free.GetValueOrDefault(spaces[index].Item1) + described;
                    }
                }
            }

            return free;
        }

        private MemoryCategoryNode Runtime()
        {
            if (_runtime is null || !Complete)
            {
                return Node(MemoryCategory.Runtime, []);
            }

            // A heap's whole reserved range (RegionOfRegions) only claims what the heaps inside it did not.
            IEnumerable<ClrNativeHeapInfo> heaps = AllNativeHeaps().Where(static h => !IsGcHeap(h));
            var byCategory = heaps.OrderBy(static h => h.State == ClrNativeHeapState.RegionOfRegions).GroupBy(static h => RuntimeCategory(h.Kind));
            Dictionary<MemoryCategory, ulong> claimed = [];
            foreach (var group in byCategory.OrderBy(static g => g.Key))
            {
                claimed[group.Key] = Claim(group.Select(static h => Range(h.MemoryRange)));
            }

            MemoryCategory[] order = [MemoryCategory.LoaderHeaps, MemoryCategory.Code, MemoryCategory.Stubs, MemoryCategory.OtherRuntimeHeaps];
            return Node(MemoryCategory.Runtime, [.. order.Select(c => Leaf(c, claimed.GetValueOrDefault(c)))]);
        }

        private MemoryCategoryNode Stacks()
        {
            if (!Described)
            {
                return Leaf(MemoryCategory.Stacks, null);
            }

            var stacks = new List<AddressRange>();
            int threads = 0;
            byte[] context = new byte[ThreadRegisters.ContextSize];
            IEnumerable<uint> ids = _target.DataReader is IThreadReader reader ? reader.EnumerateOSThreadIds() : [];
            Dictionary<ulong, List<AddressRange>>? allocations = _map!.Source == MemoryMapSource.MinidumpMemoryInfo
                ? _map.Regions.Where(static r => r.Committed).GroupBy(static r => r.AllocationBase).ToDictionary(static g => g.Key, static g => g.Select(static r => r.Range).ToList())
                : null;
            foreach (uint id in ids)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (ThreadRegisters.Read(_target.DataReader, id, context) is not var (stackPointer, _) || RegionAt(stackPointer) is not { } region)
                {
                    continue;
                }

                threads++;

                // A Windows stack is one reservation whose committed part grows down. Elsewhere it is one mapping, with
                // a guard page below it; a core can merge it with writable memory above it, and where the thread's
                // control block marks the top of the stack, the claim ends there.
                if (allocations is not null && allocations.TryGetValue(region.AllocationBase, out var parts))
                {
                    stacks.AddRange(parts);
                }
                else if (_map.ThreadPointers.TryGetValue(id, out ulong pointer) && pointer > stackPointer && pointer < region.Range.End)
                {
                    stacks.Add(region.Range with { End = Math.Min(region.Range.End, (pointer | (PageSize - 1)) + 1) });
                }
                else
                {
                    stacks.Add(region.Range);
                }
            }

            return Leaf(MemoryCategory.Stacks, Claim(stacks)) with { Count = threads };
        }

        private MemoryCategoryNode Images()
        {
            if (!Described)
            {
                return Node(MemoryCategory.Images, []);
            }

            HashSet<ulong> managedBases = _runtime is null ? [] : [.. _runtime.EnumerateModules().Where(static m => m.ImageBase != 0).Select(static m => m.ImageBase)];
            HashSet<string> managedFiles = _runtime is null ? [] : [.. _runtime.EnumerateModules().Select(static m => m.Name).OfType<string>()];

            // Off Windows, ClrMD lists every mapped file that is not ELF as a PE module, so only the files of native
            // modules and of the runtime's assemblies are images; other mapped files are data.
            HashSet<string> moduleFiles =
            [
                .. _target.EnumerateModules().Where(static m => m.Kind is ModuleKind.Elf or ModuleKind.MachO).Select(static m => m.FileName).Where(static f => !string.IsNullOrEmpty(f)),
                .. managedFiles,
            ];
            var managed = new List<AddressRange>();
            var native = new List<AddressRange>();
            HashSet<string> managedSeen = [], nativeSeen = [];
            foreach (MapRegion region in Committed(Backing: null))
            {
                bool isImage = region.Backing == RegionBacking.Image || (region.File is { } file && moduleFiles.Contains(file));
                if (!isImage)
                {
                    continue;
                }

                bool isManaged = managedBases.Contains(region.AllocationBase) || (region.File is { } name && managedFiles.Contains(name));
                (isManaged ? managed : native).Add(region.Range);
                (isManaged ? managedSeen : nativeSeen).Add(region.File ?? region.AllocationBase.ToString("x", System.Globalization.CultureInfo.InvariantCulture));
            }

            foreach (AddressRange image in MachOImages())
            {
                (managedBases.Contains(image.Start) ? managed : native).Add(image);
                (managedBases.Contains(image.Start) ? managedSeen : nativeSeen).Add(image.Start.ToString("x", System.Globalization.CultureInfo.InvariantCulture));
            }

            return Node(MemoryCategory.Images,
            [
                Leaf(MemoryCategory.ManagedImages, Claim(managed)) with { Count = managedSeen.Count },
                Leaf(MemoryCategory.NativeImages, Claim(native)) with { Count = nativeSeen.Count },
            ]);
        }

        /// <summary>
        /// A Mach-O core holds only some pages of the loaded images, so their ranges come from the module list. Other
        /// formats describe images themselves.
        /// </summary>
        private IEnumerable<AddressRange> MachOImages()
        {
            if (_map?.Source != MemoryMapSource.MachOCore)
            {
                return [];
            }

            IEnumerable<AddressRange> native = _target.EnumerateModules().Where(static m => m.Kind == ModuleKind.MachO && m.ImageBase != 0 && m.ImageSize > 0).Select(static m => new AddressRange(m.ImageBase, m.ImageBase + (ulong)m.ImageSize));
            IEnumerable<AddressRange> managed = _runtime?.EnumerateModules().Where(static m => m.ImageBase != 0 && m.Size > 0).Select(static m => new AddressRange(m.ImageBase, m.ImageBase + m.Size)) ?? [];
            return native.Concat(managed);
        }

        private MapRegion? RegionAt(ulong address)
        {
            IReadOnlyList<MapRegion> regions = _map!.Regions;
            int low = 0, high = regions.Count - 1;
            while (low <= high)
            {
                int middle = low + ((high - low) / 2);
                if (address < regions[middle].Range.Start)
                {
                    high = middle - 1;
                }
                else if (address >= regions[middle].Range.End)
                {
                    low = middle + 1;
                }
                else
                {
                    return regions[middle].Committed ? regions[middle] : null;
                }
            }

            return null;
        }

        private IEnumerable<MapRegion> Committed(RegionBacking? Backing) =>
            _map?.Source is null or MemoryMapSource.MinidumpSavedMemory ? [] : _map.Regions.Where(r => r.Committed && (Backing is null || r.Backing == Backing));

        private AddressRanges Ranges(RegionBacking backing) => AddressRanges.From(Committed(backing).Select(static r => r.Range));

        private IEnumerable<AddressRange> NativeHeaps(Func<ClrNativeHeapInfo, bool> predicate) =>
            AllNativeHeaps().Where(predicate).Select(static h => Range(h.MemoryRange));

        private List<ClrNativeHeapInfo> AllNativeHeaps() => _nativeHeaps ??= _runtime is null ? [] : [.. _runtime.EnumerateClrNativeHeaps()];

        /// <summary>Takes the unclaimed committed part of <paramref name="ranges"/> and returns its size.</summary>
        private ulong Claim(IEnumerable<AddressRange> ranges)
        {
            AddressRanges taken = AddressRanges.From(ranges).Intersect(_unclaimed);
            _unclaimed = _unclaimed.Subtract(taken);
            return taken.Length;
        }

        private ulong Claim(AddressRanges ranges) => Claim(ranges.Ranges);

        /// <summary>
        /// Claims ranges the runtime records as committed. When the dump does not describe the address space, their
        /// size still comes from the runtime's own records.
        /// </summary>
        private ulong? ClaimKnown(IEnumerable<AddressRange> ranges) =>
            Complete ? Claim(ranges) : _runtime is null ? null : AddressRanges.From(ranges).Length;

        private static bool IsGcHeap(ClrNativeHeapInfo heap) =>
            IsFreeRegion(heap) || heap.Kind is NativeHeapKind.GCBookkeeping or NativeHeapKind.HandleTable;

        private static bool IsFreeRegion(ClrNativeHeapInfo heap) =>
            heap.Kind is NativeHeapKind.GCFreeRegion or NativeHeapKind.GCFreeGlobalHugeRegion or NativeHeapKind.GCFreeGlobalRegion
                or NativeHeapKind.GCFreeSohSegment or NativeHeapKind.GCFreeUohSegment;

        private static MemoryCategory RuntimeCategory(NativeHeapKind kind) => kind switch
        {
            NativeHeapKind.HighFrequencyHeap or NativeHeapKind.LowFrequencyHeap => MemoryCategory.LoaderHeaps,
            NativeHeapKind.LoaderCodeHeap or NativeHeapKind.HostCodeHeap => MemoryCategory.Code,
            NativeHeapKind.IndirectionCellHeap or NativeHeapKind.LookupHeap or NativeHeapKind.ResolveHeap or NativeHeapKind.DispatchHeap
                or NativeHeapKind.CacheEntryHeap or NativeHeapKind.VtableHeap or NativeHeapKind.StubHeap or NativeHeapKind.ExecutableHeap
                or NativeHeapKind.FixupPrecodeHeap or NativeHeapKind.NewStubPrecodeHeap or NativeHeapKind.ThunkHeap => MemoryCategory.Stubs,
            _ => MemoryCategory.OtherRuntimeHeaps,
        };

        private static AddressRange Range(MemoryRange range) => new(range.Start, range.End);

        private static MemoryCategoryNode Leaf(MemoryCategory category, ulong? bytes, ulong? freeBytes = null) =>
            new() { Category = category, Bytes = bytes, Count = null, FreeBytes = freeBytes, Children = [] };

        /// <summary>A category whose size is the sum of its children, or null when any child is unknown.</summary>
        private static MemoryCategoryNode Node(MemoryCategory category, List<MemoryCategoryNode> children)
        {
            ulong? bytes = children.Count == 0 || children.Any(static c => c.Bytes is null) ? null : children.Aggregate(0UL, static (sum, c) => sum + c.Bytes!.Value);
            return new() { Category = category, Bytes = bytes, Count = null, FreeBytes = null, Children = Sorted(children) };
        }

        /// <summary>Largest first, unknown last, then in declaration order so equal sizes keep a stable order.</summary>
        private static IReadOnlyList<MemoryCategoryNode> Sorted(IEnumerable<MemoryCategoryNode> nodes) =>
            [.. nodes.OrderBy(static n => n.Bytes is null).ThenByDescending(static n => n.Bytes ?? 0).ThenBy(static n => n.Category)];
    }
}
