// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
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

/// <summary>A contiguous block of native memory that no category claims.</summary>
/// <param name="Range">The addresses.</param>
/// <param name="WrittenBytes">Bytes in pages of it that the dump holds and that hold a non-zero byte.</param>
/// <param name="MissingBytes">Bytes in pages of it that the dump lacks, which may or may not hold data.</param>
internal readonly record struct NativeBlock(AddressRange Range, ulong WrittenBytes, ulong MissingBytes);

/// <summary>Splits the committed memory a dump describes into categories that each count a byte once.</summary>
public static class MemoryComposition
{
    private const int CancellationInterval = 4096;
    private const int ScanBytes = 1024 * 1024;
    private const uint MaxLoadCommandBytes = 1024 * 1024;
    private const uint DylibInSharedCache = 0x8000_0000; // MH_DYLIB_IN_CACHE
    private const string ViewHandleType = "Microsoft.Win32.SafeHandles.SafeMemoryMappedViewHandle";
    private const int HandleClosed = 1; // SafeHandle.StateBits.Closed

    /// <summary>Twice the largest shared region macOS maps (8 GiB on x64): a wider span comes from a damaged header.</summary>
    private const ulong MaxSharedCacheBytes = 16UL << 30;

    /// <summary>Measures where the memory of <paramref name="session"/>'s process goes.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static MemoryReport Measure(DumpSession session, MemoryOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        return Measure(session.Summary, session.MemoryMap, session.Target, session.Runtime, session.Dac, options ?? new MemoryOptions(), cancellationToken).Report;
    }

    /// <summary>
    /// Measures the memory of a dump's process, and returns with the report the blocks of native memory nothing
    /// claims, or null when the dump cannot tell them apart.
    /// </summary>
    internal static (MemoryReport Report, IReadOnlyList<NativeBlock>? Unclaimed) Measure(
        DumpSummary summary, DumpMemoryMap? map, DataTarget target, ClrRuntime? runtime, DacProcess? dac, MemoryOptions options, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var composer = new Composer(map, target, runtime, dac, HeapState.Of(summary), cancellationToken);
        (IReadOnlyList<MemoryCategoryNode> categories, IReadOnlyList<NativeBlock>? unclaimed, long walkMs) = composer.Compose(options.MeasureFreeSpace);
        MemoryTotals totals = composer.Totals;
        var report = new MemoryReport
        {
            SchemaVersion = MemoryReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = summary,
            Status = composer.Reason is null ? AnalysisStatus.Complete : AnalysisStatus.Partial,
            ReasonCode = composer.Reason,
            Note = composer.Note,
            Source = composer.Source,
            Totals = totals,
            ProcessCounters = map?.Counters,
            Categories = categories,
            NativeShare = unclaimed is not null && totals.PrivateBytes is { } privateBytes ? NativeMemoryRule.ShareOf(unclaimed, privateBytes, composer.Source) : null,
            Timing = new MemoryTiming { TotalMs = stopwatch.ElapsedMilliseconds, HeapWalkMs = walkMs },
        };
        return (report, unclaimed);
    }

    /// <summary>
    /// Claims committed memory for one category after another, in order of how specifically each knows its memory:
    /// the GC, the runtime's heaps, thread stacks, images, mapped files; what is left is native memory nothing claims.
    /// A claim takes only addresses the dump describes as committed that no earlier claim took, so the categories
    /// add up to the total by construction.
    /// </summary>
    /// <summary>
    /// The memory the GC keeps for objects: the committed memory of each segment, which holds its objects and, past them,
    /// what objects it freed left behind, and the regions the GC freed.
    /// </summary>
    internal static AddressRanges GcMemory(ClrRuntime runtime) => AddressRanges.From(
    [
        .. runtime.Heap.Segments.Select(static s => Range(s.CommittedMemory)),
        .. runtime.EnumerateClrNativeHeaps().Where(IsFreeRegion).Select(static h => Range(h.MemoryRange)),
    ]);

    private static AddressRange Range(MemoryRange range) => new(range.Start, range.End);

    /// <summary>Whether the garbage collector keeps the memory for later, and no object is in it.</summary>
    internal static bool IsFreeRegion(ClrNativeHeapInfo heap) =>
        heap.Kind is NativeHeapKind.GCFreeRegion or NativeHeapKind.GCFreeGlobalHugeRegion or NativeHeapKind.GCFreeGlobalRegion
            or NativeHeapKind.GCFreeSohSegment or NativeHeapKind.GCFreeUohSegment;

    private sealed class Composer
    {
        private readonly DumpMemoryMap? _map;
        private readonly DataTarget _target;
        private readonly ClrRuntime? _runtime;
        private readonly DacProcess? _dac;
        private readonly HeapState _heap;
        private readonly CancellationToken _cancellationToken;
        private readonly List<MachOImage> _machOImages;
        private readonly AddressRange? _sharedCache;
        private readonly AddressRanges _committed;
        private AddressRanges _unclaimed;
        private AddressRanges _unnamedFiles = AddressRanges.From([]);
        private List<ClrNativeHeapInfo>? _nativeHeaps;

        public Composer(DumpMemoryMap? map, DataTarget target, ClrRuntime? runtime, DacProcess? dac, HeapState heap, CancellationToken cancellationToken)
        {
            _map = map;
            _target = target;
            _runtime = runtime;
            _dac = dac;
            _heap = heap;
            _cancellationToken = cancellationToken;
            Source = map?.Source ?? MemoryMapKind.None;
            _machOImages = MachOImages();
            _sharedCache = SharedCache(_machOImages);

            // A Mach-O core holds only the pages of an image that the dump writer needed, so an image's own segments
            // count in full, except in the dyld shared cache: every process maps the whole cache, and it counts only
            // where the core holds a page of it.
            IEnumerable<AddressRange> images = _machOImages.Where(static i => !i.InSharedCache).SelectMany(static i => i.Segments);
            _committed = AddressRanges.From([.. Committed(backing: null).Select(static r => r.Range), .. images]);
            _unclaimed = _committed;
            (Reason, Note) = Completeness();
        }

        public MemoryMapKind Source { get; }

        private bool IsCore => Source is MemoryMapKind.ElfCore or MemoryMapKind.MachOCore;

        public OutcomeReason? Reason { get; }

        public string? Note { get; }

        /// <summary>Whether the dump describes all committed memory, so every category can be measured.</summary>
        [MemberNotNullWhen(true, nameof(_map))]
        private bool Complete => _map is not null && Reason is null;

        /// <summary>
        /// Whether the dump describes the address space, even if the runtime's part cannot be told apart. Only a
        /// Windows memory information list describes it without the runtime's help, which tells whether an ELF or
        /// Mach-O core holds the process's private memory; the runtime's part cannot be told apart without the runtime
        /// or without the GC's records of its heap.
        /// </summary>
        [MemberNotNullWhen(true, nameof(_map))]
        private bool Described => _map is not null && (Reason is null || (_map.Source == MemoryMapKind.MinidumpMemoryInfo && (_runtime is null || _runtime.Heap.Segments.IsEmpty)));

        /// <summary>The totals, once <see cref="Compose"/> has found the mapped files.</summary>
        public MemoryTotals Totals => new()
        {
            CommittedBytes = Described ? _committed.Length : null,
            PrivateBytes = Described ? _committed.Subtract(AddressRanges.From([.. Ranges(RegionBacking.Image), .. Ranges(RegionBacking.Mapped), .. MachOImageRanges(), .. _unnamedFiles.Ranges])).Length : null,
            ReservedBytes = _map is { KnowsReserved: true } ? _map.Regions.Where(static r => !r.Committed).Aggregate(0UL, static (sum, r) => sum + r.Range.Length) : null,
            ResidentBytes = _map?.Counters?.WorkingSetBytes,
        };

        public (IReadOnlyList<MemoryCategoryNode> Categories, IReadOnlyList<NativeBlock>? Unclaimed, long WalkMs) Compose(bool measureFreeSpace)
        {
            MemoryCategoryNode managed = ManagedHeap(measureFreeSpace, out long walkMs);
            MemoryCategoryNode runtime = Runtime();

            // The handles of the views say where each starts and ends, while a stack's region can hold more than the stack: a
            // core merges a region with one of the same protection right above it.
            _unnamedFiles = Take(MappedViews());
            List<MemoryCategoryNode> categories = [managed, runtime, Stacks(), Images(), MappedFiles()];
            if (!Complete)
            {
                categories.Add(Leaf(MemoryCategory.NativeUnclaimed, null));
                return (Sorted(categories), null, walkMs);
            }

            List<NativeBlock> unclaimed = [.. _unclaimed.Ranges.Select(r => Scan(_target.DataReader.Read, r, _map.Held, _map.PageSize, _cancellationToken))];
            categories.Add(Leaf(MemoryCategory.NativeUnclaimed, _unclaimed.Length) with
            {
                WrittenBytes = unclaimed.Aggregate(0UL, static (sum, b) => sum + b.WrittenBytes),
                MissingBytes = unclaimed.Aggregate(0UL, static (sum, b) => sum + b.MissingBytes),
            });
            return (Sorted(categories), unclaimed, walkMs);
        }

        private (OutcomeReason?, string?) Completeness()
        {
            if (_map is null)
            {
                return (OutcomeReason.MemoryMapNotInDump,
                    $"DumpMiner could not read the dump's description of the address space: the file is not a Windows minidump, ELF core or Mach-O core, or its index is damaged. To measure the memory, {HeapState.FullDumpInstruction}.");
            }

            if (_map.Source == MemoryMapKind.MinidumpSavedMemory)
            {
                return (OutcomeReason.MemoryMapNotInDump,
                    $"The dump's list of the process's memory regions is missing or damaged, so only the memory it saved is known. To measure it, {HeapState.FullDumpInstruction}.");
            }

            if (_runtime is null)
            {
                return (OutcomeReason.NoRuntime, "DumpMiner could not read the .NET runtime in the dump, so the memory of the GC and the runtime cannot be told apart from other native memory.");
            }

            // A running process always has some GC memory; without the GC's records, its memory would pass for native.
            if (_runtime.Heap.Segments.IsEmpty)
            {
                return (OutcomeReason.MemoryNotInDump,
                    $"The dump lacks the GC's records of its heap, so the managed heap cannot be told apart from native memory. To measure it, {HeapState.FullDumpInstruction}.");
            }

            // Windows dumps list every region whether or not they saved it. ELF and Mach-O cores describe what they
            // saved, and dumps written without the heap leave out the process's private memory with it.
            if (_map.Source != MemoryMapKind.MinidumpMemoryInfo && _heap is not { Walkable: true } and not { Coverage: 1 })
            {
                return (OutcomeReason.MemoryNotInDump,
                    $"The dump leaves out the process's private memory, such as the managed heap and native allocations, so of the managed heap only the size of each generation can be measured, from the runtime's own records, and not the objects in it. To measure the rest, {HeapState.FullDumpInstruction}.");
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
                    (CollectionsMarshal.GetValueRefOrAddDefault(spaces, category, out _) ??= []).Add(range);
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
            ulong? totalFree = free?.Values.Aggregate(0UL, static (sum, b) => sum + b);
            return Node(MemoryCategory.ManagedHeap, children) with { FreeBytes = totalFree };
        }

        /// <summary>The object space of a segment, by generation; LOH, POH and frozen segments hold one space each.</summary>
        private static IEnumerable<(MemoryCategory Category, AddressRange Range)> Spaces(ClrSegment segment)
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
                var spaces = Spaces(segment).Where(static s => s.Range.Length > 0).ToArray();
                int cursor = _committed.Seek(segment.Start);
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

                    // Without a description of the address space, the runtime's records are all there is, as for the generations.
                    ulong described = Described ? _committed.Overlap(new(obj.Address, obj.Address + obj.Size), ref cursor) : obj.Size;
                    foreach (var (category, range) in spaces)
                    {
                        if (described > 0 && obj.Address >= range.Start && obj.Address < range.End)
                        {
                            CollectionsMarshal.GetValueRefOrAddDefault(free, category, out _) += described;
                            break;
                        }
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
            Dictionary<ulong, List<AddressRange>>? allocations = _map.Source == MemoryMapKind.MinidumpMemoryInfo
                ? _map.Regions.Where(static r => r.Committed).GroupBy(static r => r.AllocationBase).ToDictionary(static g => g.Key, static g => g.Select(static r => r.Range).ToList())
                : null;
            Dictionary<uint, StackBounds> bounds = _runtime is null || allocations is not null ? [] : StackBounds.Read(_runtime);
            foreach (uint id in ids)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (ThreadRegisters.Read(_target.DataReader, id, context) is not var (stackPointer, _) || RegionAt(stackPointer) is not { } region)
                {
                    continue;
                }

                threads++;

                // A Windows stack is one reservation whose committed part grows down.
                if (allocations is not null && allocations.TryGetValue(region.AllocationBase, out var parts))
                {
                    stacks.AddRange(parts);
                    continue;
                }

                ulong? controlBlock = _map.ThreadPointers.TryGetValue(id, out ulong pointer) ? pointer : null;
                ulong? stackBase = bounds.TryGetValue(id, out StackBounds own) ? own.Base : null;
                stacks.Add(StackOf(region.Range, stackPointer, _map.Source == MemoryMapKind.MachOCore ? controlBlock ?? stackBase : controlBlock, stackBase, _map.PageSize));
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
            // modules and of the runtime's assemblies are images; other mapped files are data. The native modules are the
            // ones the Modules tab lists, the dynamic loader that ClrMD leaves out included.
            HashSet<string> moduleFiles =
            [
                .. DumpModules.All(_target, _map).Where(static m => m.Kind is ModuleKind.Elf or ModuleKind.MachO).Select(static m => m.FileName).Where(static f => !string.IsNullOrEmpty(f)),
                .. managedFiles,
            ];
            var managed = new List<AddressRange>();
            var native = new List<AddressRange>();
            HashSet<string> managedSeen = [], nativeSeen = [];
            foreach (MapRegion region in Committed(backing: null))
            {
                if (region.Backing != RegionBacking.Image && !(region.File is { } file && moduleFiles.Contains(file)))
                {
                    continue;
                }

                bool isManaged = managedBases.Contains(region.AllocationBase) || (region.File is { } name && managedFiles.Contains(name));
                (isManaged ? managed : native).Add(region.Range);
                (isManaged ? managedSeen : nativeSeen).Add(region.File ?? Hex.Address(region.AllocationBase));
            }

            foreach (MachOImage image in _machOImages)
            {
                (image.Managed ? managed : native).AddRange(image.Segments);
                (image.Managed ? managedSeen : nativeSeen).Add(Hex.Address(image.Base));
            }

            if (_sharedCache is { } cache)
            {
                native.Add(cache);
            }

            return Node(MemoryCategory.Images,
            [
                Leaf(MemoryCategory.ManagedImages, Claim(managed)) with { Count = managedSeen.Count },
                Leaf(MemoryCategory.NativeImages, Claim(native)) with { Count = nativeSeen.Count },
            ]);
        }

        private MemoryCategoryNode MappedFiles()
        {
            if (!Described)
            {
                return Leaf(MemoryCategory.MappedFiles, null);
            }

            // A core names only the files of loaded modules, and does not tell any other mapped file or shared memory from
            // private memory. Two things show them: the handles of the program's own views, and in an ELF core a segment
            // that the process may only read, since a program writes to the memory it allocates.
            ulong named = Claim(Ranges(RegionBacking.Mapped));
            AddressRanges readOnly = IsCore ? Take(Committed(RegionBacking.Private).Where(static r => r.Protection == RegionProtection.Read).Select(static r => r.Range)) : AddressRanges.From([]);
            _unnamedFiles = AddressRanges.From([.. _unnamedFiles.Ranges, .. readOnly.Ranges]);
            return Leaf(MemoryCategory.MappedFiles, named + _unnamedFiles.Length);
        }

        /// <summary>
        /// The views of the program's <c>MemoryMappedFile</c>s, where the dump does not tell them from private memory. A view
        /// stays mapped until its handle is closed or finalized, and until then the handle is in the finalization queue.
        /// </summary>
        private IEnumerable<AddressRange> MappedViews()
        {
            if (!Described || !IsCore || _runtime is null || !_heap.Holds(HeapAccess.Objects))
            {
                yield break;
            }

            ClrHeap heap = _runtime.Heap;
            foreach (ClrObject handle in heap.EnumerateFinalizableObjects().Concat(heap.EnumerateFinalizerRoots().Select(static r => r.Object)))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (handle.Type?.DisplayName == ViewHandleType
                    && handle.TryReadField("_state", out int state) && (state & HandleClosed) == 0
                    && handle.TryReadField("handle", out nuint start) && start != 0
                    && handle.TryReadField("_numBytes", out nuint length) && length > 0 && length < nuint.MaxValue - start)
                {
                    yield return new(start, NextPage(start + length - 1, _map.PageSize));
                }
            }
        }

        /// <summary>
        /// The loaded images of a Mach-O core. A core holds only some pages of the images, and an image in the dyld
        /// shared cache has its segments far apart, so a native image's memory comes from the segments its load
        /// commands list, read from the dump; the module list's size is the fallback when the dump lacks them.
        /// </summary>
        private List<MachOImage> MachOImages()
        {
            if (_map?.Source != MemoryMapKind.MachOCore)
            {
                return [];
            }

            var images = new List<MachOImage>();
            foreach (ModuleInfo module in _target.EnumerateModules())
            {
                if (module.Kind == ModuleKind.MachO && module.ImageBase != 0)
                {
                    MachOImage? image = LoadedSegments(_target.DataReader.Read, module.ImageBase);
                    if (image is null && module.ImageSize > 0)
                    {
                        image = new(module.ImageBase, [new(module.ImageBase, module.ImageBase + (ulong)module.ImageSize)], InSharedCache: false, Managed: false);
                    }

                    if (image is { } found)
                    {
                        images.Add(found);
                    }
                }
            }

            foreach (ClrModule module in _runtime?.EnumerateModules() ?? [])
            {
                if (module.ImageBase != 0 && module.Size > 0)
                {
                    images.Add(new(module.ImageBase, [new(module.ImageBase, module.ImageBase + module.Size)], InSharedCache: false, Managed: true));
                }
            }

            return images;
        }

        private IEnumerable<AddressRange> MachOImageRanges() =>
            [.. _machOImages.SelectMany(static i => i.Segments), .. _sharedCache is { } cache ? [cache] : Array.Empty<AddressRange>()];

        private MapRegion? RegionAt(ulong address) => _map!.RegionAt(address);

        private IEnumerable<MapRegion> Committed(RegionBacking? backing) =>
            _map?.Source is null or MemoryMapKind.MinidumpSavedMemory ? [] : _map.Regions.Where(r => r.Committed && (backing is null || r.Backing == backing));

        private IEnumerable<AddressRange> Ranges(RegionBacking backing) => Committed(backing).Select(static r => r.Range);

        private IEnumerable<AddressRange> NativeHeaps(Func<ClrNativeHeapInfo, bool> predicate) =>
            AllNativeHeaps().Where(predicate).Select(static h => Range(h.MemoryRange));

        private List<ClrNativeHeapInfo> AllNativeHeaps() => _nativeHeaps ??= _runtime is null ? [] :
        [
            .. _runtime.EnumerateClrNativeHeaps().Where(static h => h.Kind is not (NativeHeapKind.LoaderCodeHeap or NativeHeapKind.HostCodeHeap)),
            .. _runtime.EnumerateJitManagers().SelectMany(m => ClrCode.Heaps(m, _dac)),
        ];

        /// <summary>Takes the unclaimed committed part of <paramref name="ranges"/> and returns its size.</summary>
        private ulong Claim(IEnumerable<AddressRange> ranges) => Take(ranges).Length;

        private AddressRanges Take(IEnumerable<AddressRange> ranges)
        {
            AddressRanges taken = AddressRanges.From(ranges).Intersect(_unclaimed);
            _unclaimed = _unclaimed.Subtract(taken);
            return taken;
        }

        /// <summary>
        /// Claims ranges the runtime records as committed. When the dump does not describe the address space, their
        /// size still comes from the runtime's own records.
        /// </summary>
        private ulong? ClaimKnown(IEnumerable<AddressRange> ranges) =>
            Complete ? Claim(ranges) : _runtime is null ? null : AddressRanges.From(ranges).Length;

        private static bool IsGcHeap(ClrNativeHeapInfo heap) =>
            IsFreeRegion(heap) || heap.Kind is NativeHeapKind.GCBookkeeping or NativeHeapKind.HandleTable;

        private static MemoryCategory RuntimeCategory(NativeHeapKind kind) => kind switch
        {
            NativeHeapKind.HighFrequencyHeap or NativeHeapKind.LowFrequencyHeap => MemoryCategory.LoaderHeaps,
            NativeHeapKind.LoaderCodeHeap or NativeHeapKind.HostCodeHeap => MemoryCategory.Code,
            NativeHeapKind.IndirectionCellHeap or NativeHeapKind.LookupHeap or NativeHeapKind.ResolveHeap or NativeHeapKind.DispatchHeap
                or NativeHeapKind.CacheEntryHeap or NativeHeapKind.VtableHeap or NativeHeapKind.StubHeap or NativeHeapKind.ExecutableHeap
                or NativeHeapKind.FixupPrecodeHeap or NativeHeapKind.NewStubPrecodeHeap or NativeHeapKind.ThunkHeap => MemoryCategory.Stubs,
            _ => MemoryCategory.OtherRuntimeHeaps,
        };

        private static MemoryCategoryNode Leaf(MemoryCategory category, ulong? bytes, ulong? freeBytes = null) =>
            new() { Category = category, Bytes = bytes, Count = null, FreeBytes = freeBytes, WrittenBytes = null, MissingBytes = null, Children = [] };

        /// <summary>A category whose size is the sum of its children, or null when any child is unknown.</summary>
        private static MemoryCategoryNode Node(MemoryCategory category, List<MemoryCategoryNode> children)
        {
            ulong? bytes = children.Count == 0 || children.Any(static c => c.Bytes is null) ? null : children.Aggregate(0UL, static (sum, c) => sum + c.Bytes!.Value);
            return new() { Category = category, Bytes = bytes, Count = null, FreeBytes = null, WrittenBytes = null, MissingBytes = null, Children = Sorted(children) };
        }

        /// <summary>Largest first, unknown last, then in declaration order so equal sizes keep a stable order.</summary>
        private static IReadOnlyList<MemoryCategoryNode> Sorted(IEnumerable<MemoryCategoryNode> nodes) =>
            [.. nodes.OrderBy(static n => n.Bytes is null).ThenByDescending(static n => n.Bytes ?? 0).ThenBy(static n => n.Category)];
    }

    /// <summary>
    /// The part of a core's <paramref name="region"/> that is a thread's stack. A stack is one mapping with a guard page below
    /// it and the thread's control block at its top, and a core can merge it with writable memory above it.
    /// </summary>
    /// <param name="region">The region that holds the thread's stack pointer.</param>
    /// <param name="stackPointer">The stack pointer.</param>
    /// <param name="controlBlock">Where the control block is, if known: an x64 ELF core tells, and on macOS it starts where the stack ends.</param>
    /// <param name="stackBase">Where the runtime recorded that the stack ends, which on Linux is the end of the mapping.</param>
    /// <param name="pageSize">The size of a page.</param>
    internal static AddressRange StackOf(AddressRange region, ulong stackPointer, ulong? controlBlock, ulong? stackBase, ulong pageSize)
    {
        return controlBlock is { } block && IsAbove(block) ? region with { End = Math.Min(region.End, NextPage(block, pageSize)) }
            : stackBase is { } end && IsAbove(end) ? region with { End = end }
            : region;

        bool IsAbove(ulong address) => address > stackPointer && address < region.End;
    }

    /// <summary>
    /// Reads a Mach-O image's header and load commands at <paramref name="imageBase"/> and returns where its segments
    /// are loaded: each segment's address plus the image's slide, which is how far the header, at the start of __TEXT,
    /// lies from the address __TEXT was linked at. An image in the shared cache does not start its file, so the segment
    /// that maps the start of the file only stands in when there is no __TEXT.
    /// </summary>
    internal static MachOImage? LoadedSegments(ReadMemory read, ulong imageBase)
    {
        Span<byte> header = stackalloc byte[DumpFormat.MachOHeaderSize];
        if (read(imageBase, header) != header.Length || BinaryPrimitives.ReadUInt32LittleEndian(header) != DumpFormat.MachOMagic64)
        {
            return null;
        }

        uint commandBytes = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
        if (commandBytes > MaxLoadCommandBytes)
        {
            return null;
        }

        byte[] commands = new byte[commandBytes];
        if (read(imageBase + DumpFormat.MachOHeaderSize, commands) != commands.Length
            || DumpFormat.MachOSegments(commands, BinaryPrimitives.ReadUInt32LittleEndian(header[16..])) is not { } segments
            || (segments.Find(static s => s.Name == "__TEXT") is { Size: > 0 } text ? text : segments.Find(static s => s.FileOffset == 0 && s.FileSize > 0)) is not { Size: > 0 } first)
        {
            return null;
        }

        ulong slide = unchecked(imageBase - first.Address);
        List<AddressRange> ranges = [];
        foreach (MachOSegment segment in segments)
        {
            // __PAGEZERO has no access at all; it only keeps the low addresses unmapped.
            ulong start = unchecked(segment.Address + slide);
            if (segment.Size > 0 && segment.MaxProtection != 0 && segment.Size <= ulong.MaxValue - start)
            {
                ranges.Add(new(start, start + segment.Size));
            }
        }

        return new(imageBase, ranges, InSharedCache: (BinaryPrimitives.ReadUInt32LittleEndian(header[24..]) & DylibInSharedCache) != 0, Managed: false);
    }

    /// <summary>
    /// The span of the dyld shared cache, from its lowest segment of a loaded image to its highest. The kernel maps the
    /// cache as one region that nothing else is mapped into, and the cache also holds images the process did not load,
    /// whose pages lie between those of the loaded ones. Null when no loaded image is in the cache, or when the span is
    /// wider than a shared region can be, so the images' own segments are claimed instead.
    /// </summary>
    internal static AddressRange? SharedCache(IEnumerable<MachOImage> images)
    {
        List<AddressRange> segments = [.. images.Where(static i => i.InSharedCache).SelectMany(static i => i.Segments)];
        return segments.Count > 0 && new AddressRange(segments.Min(static s => s.Start), segments.Max(static s => s.End)) is { Length: <= MaxSharedCacheBytes } span
            ? span
            : null;
    }

    /// <summary>
    /// Measures a block of native memory: the bytes in pages that hold a non-zero byte, and those the dump lacks. Only
    /// the parts the dump's index says it <paramref name="held"/> are read, so a damaged index costs no more than the
    /// file's size. Linux and macOS back a page with memory only once the process writes it, so a page that is still
    /// all zero cost nothing there; a page the process wrote only zeros to counts as unwritten.
    /// </summary>
    internal static NativeBlock Scan(ReadMemory read, AddressRange range, AddressRanges held, ulong pageSize, CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ScanBytes);
        try
        {
            ulong written = 0, readable = 0;
            foreach (AddressRange part in AddressRanges.From([range]).Intersect(held).Ranges)
            {
                for (ulong address = part.Start; address < part.End;)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Span<byte> chunk = buffer.AsSpan(0, (int)Math.Min(ScanBytes, part.End - address));
                    int count = read(address, chunk);
                    if (count <= 0)
                    {
                        // A reader can return nothing for a read that runs past what the file holds, so try one page;
                        // when that fails too, the file lacks the rest of the part, as a truncated dump does.
                        chunk = chunk[..(int)Math.Min((ulong)chunk.Length, NextPage(address, pageSize) - address)];
                        count = read(address, chunk);
                        if (count <= 0)
                        {
                            break;
                        }
                    }

                    // Page boundaries are absolute addresses; a read can start or end inside a page.
                    for (int offset = 0; offset < count;)
                    {
                        int page = (int)Math.Min(NextPage(address + (ulong)offset, pageSize) - (address + (ulong)offset), (ulong)(count - offset));
                        if (chunk.Slice(offset, page).ContainsAnyExcept((byte)0))
                        {
                            written += (ulong)page;
                        }

                        offset += page;
                    }

                    readable += (ulong)count;
                    address += (ulong)count;
                }
            }

            return new(range, written, range.Length - readable);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>The start of the page after the one <paramref name="address"/> is in; the last address when there is none.</summary>
    private static ulong NextPage(ulong address, ulong pageSize) => (address | (pageSize - 1)) is var last && last == ulong.MaxValue ? last : last + 1;

    /// <summary>A loaded Mach-O image and where its segments are.</summary>
    internal readonly record struct MachOImage(ulong Base, List<AddressRange> Segments, bool InSharedCache, bool Managed);
}
