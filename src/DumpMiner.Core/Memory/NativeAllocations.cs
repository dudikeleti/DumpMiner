// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Buffers.Binary;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Memory;

/// <summary>How an allocation of native memory was told apart from the memory around it.</summary>
internal enum NativeAllocationKind
{
    /// <summary>Memory not split further: an allocator's heap of small allocations, or memory of an allocator DumpMiner does not read.</summary>
    Block,

    /// <summary>A large allocation that glibc's malloc mapped by itself, found by its chunk header.</summary>
    MallocMapped,

    /// <summary>A Windows allocation of address space (VirtualAlloc), whose regions share an allocation base; a heap can divide it further.</summary>
    AddressSpace,

    /// <summary>
    /// A large block of a Windows heap, which the heap reserved by itself: an allocation of address space that starts
    /// with the heap's header for it, found by the sizes the header records.
    /// </summary>
    HeapBlock,
}

/// <summary>An allocation in the native memory that nothing claims.</summary>
/// <param name="Range">Its addresses, the allocator's header included.</param>
/// <param name="Kind">How it was told apart.</param>
internal readonly record struct NativeAllocation(AddressRange Range, NativeAllocationKind Kind)
{
    /// <summary>
    /// Whether an allocator handed it out to the program, which frees it with the pointer it got: a chunk glibc mapped by
    /// itself or a Windows heap's large block. Other address space can be the system's or the runtime's own, which they
    /// reach in ways a scan for pointers does not read, so only these are called lost when nothing points to their start.
    /// </summary>
    public bool HandedOut => Kind is NativeAllocationKind.MallocMapped or NativeAllocationKind.HeapBlock;

    /// <summary>
    /// The bytes of the allocator's header at its start, before the memory the allocator handed out: glibc's chunk
    /// header, or the header a Windows heap links its large blocks with.
    /// </summary>
    public ulong HeaderBytes => Kind switch
    {
        NativeAllocationKind.MallocMapped => NativeAllocations.ChunkHeaderBytes,
        NativeAllocationKind.HeapBlock => NativeAllocations.HeapBlockHeaderBytes,
        _ => 0,
    };
}

/// <summary>What points into one allocation.</summary>
/// <param name="Words">Words in the process's memory outside the allocation, including the live part of each thread's stack, and thread registers that point to where the memory the allocator handed out starts, past its header, or up to <see cref="NativeAllocations.MaxStartOffset"/> bytes further; none for a block that is not split.</param>
/// <param name="Holders">Managed objects that hold such a word pointing to where the memory the allocator handed out starts, or a little further, the first <see cref="NativeAllocations.MaxHolders"/>.</param>
internal sealed record NativeAllocationReferences(int Words, IReadOnlyList<ClrObject> Holders);

/// <summary>The allocations of the native memory nothing claims and what points into them.</summary>
/// <param name="Allocations">The allocations, by address.</param>
/// <param name="References">What points into each allocation, by its index in <paramref name="Allocations"/>.</param>
/// <param name="ScannedBytes">Bytes of the process's memory read for pointers.</param>
/// <param name="Complete">Whether every byte the dump holds was read; false when the scan stopped at its limit.</param>
internal sealed record NativeAllocationScan(IReadOnlyList<NativeAllocation> Allocations, IReadOnlyList<NativeAllocationReferences> References, ulong ScannedBytes, bool Complete);

/// <summary>
/// Splits the native memory that nothing claims into the allocations the allocator made, where the dump tells them
/// apart, and looks through the process's memory for pointers to the start of each, as a leak checker does: an
/// allocation that no word of the process's memory, no live stack slot and no register points to the start of is one
/// the program lost.
/// </summary>
internal static class NativeAllocations
{
    /// <summary>The most holder objects kept for one allocation.</summary>
    public const int MaxHolders = 20;

    // glibc maps an allocation by itself from M_MMAP_THRESHOLD up: 128 KiB at first, more once the program frees such
    // chunks. A smaller page that looks like such a chunk's header is more likely data.
    private const ulong MinMappedChunk = 128 * 1024;
    private const ulong ChunkFlags = 0x7;
    private const ulong IsMmapped = 0x2;
    internal const int ChunkHeaderBytes = 16;

    // A Windows heap's large block starts with a 64-byte header: links to the heap's other large blocks (the list's
    // head is in the heap), then, at 0x20 and 0x28, the bytes committed and reserved for the block.
    internal const int HeapBlockHeaderBytes = 0x40;
    private const int HeapBlockCommitted = 0x20;
    private const int HeapBlockReserved = 0x28;
    private const int ScanChunkBytes = 1024 * 1024;
    private const int MaxObjectLookups = 100_000;

    /// <summary>
    /// How far past the start of the memory an allocator handed out a word can point and still keep the allocation. The
    /// program frees an allocation with the address it got, so a word that points deeper in cannot free it: such words
    /// are mostly values that only look like addresses, as the hash codes of a table do whose high bits match the heap's
    /// addresses. An aligned allocation, as _aligned_malloc makes over a larger one, hands out an address up to its
    /// alignment past the start, so up to a page counts.
    /// </summary>
    internal const ulong MaxStartOffset = 4096;

    // A pointer the allocator handed out points just past its header, or a little further for an aligned allocation. A
    // pointer further in can be to an allocation the memory holds of its own, as a Windows heap's segment does, so the
    // object that holds it is not named as holding all of the memory.
    private const ulong MaxHolderOffset = 64;

    /// <summary>
    /// Splits <paramref name="blocks"/> into allocations: on Windows by allocation base, under glibc by the headers of
    /// the chunks malloc mapped by itself; other memory stays as it is.
    /// </summary>
    public static List<NativeAllocation> Split(IReadOnlyList<NativeBlock> blocks, DumpMemoryMap map, ReadMemory read, bool glibc)
    {
        var allocations = new List<NativeAllocation>();
        foreach (NativeBlock block in blocks)
        {
            if (map.Source == MemoryMapKind.MinidumpMemoryInfo)
            {
                ByAllocationBase(block.Range, map.Regions, read, allocations);
            }
            else if (glibc)
            {
                ByMappedChunks(block.Range, read, map.PageSize, allocations);
            }
            else
            {
                allocations.Add(new(block.Range, NativeAllocationKind.Block));
            }
        }

        return allocations;
    }

    /// <summary>
    /// Reads every word the dump holds, and the registers of every thread, for pointers to the start of each of
    /// <paramref name="allocations"/>, up to <paramref name="maxBytes"/> of memory. Words of a thread's stack below its stack pointer are left over from
    /// calls that returned, and words in <paramref name="gcMemory"/>, the memory the GC keeps for objects, outside an
    /// object are left over from objects the GC freed: a compacting GC moves the objects that live and leaves the bytes of
    /// the dead ones behind them. Neither counts. With <paramref name="holds"/>, a word in an object counts only if the
    /// object holds it, and the object is one of the allocation's holders; without it, every word in an object counts and
    /// no holder is named.
    /// </summary>
    public static NativeAllocationScan Scan(
        IReadOnlyList<NativeAllocation> allocations,
        AddressRanges held,
        AddressRanges gcMemory,
        ReadMemory read,
        IReadOnlyList<(AddressRange Stack, ulong StackPointer, ulong[] Registers)> threads,
        ClrHeap? heap,
        Func<ClrObject, bool>? holds,
        ulong maxBytes,
        CancellationToken cancellationToken)
    {
        int count = allocations.Count;
        int[] words = new int[count];
        var holders = new List<ClrObject>?[count];
        if (count == 0)
        {
            return new([], [], 0, Complete: true);
        }

        ulong[] starts = [.. allocations.Select(static a => a.Range.Start)];
        ulong low = starts[0], high = allocations[^1].Range.End;
        int lookups = 0;

        // A block that is not split holds allocations of its own, so what points into it says nothing of any of them.
        // A word that points into an allocator's header is the allocator's own, such as a Windows heap's link from one
        // large block to the next, and one that points deeper in than MaxStartOffset is not one the program can free
        // the allocation with.
        int Find(ulong value)
        {
            if (value - low >= high - low)
            {
                return -1;
            }

            int index = Array.BinarySearch(starts, value);
            index = index >= 0 ? index : ~index - 1;
            return index >= 0 && value < allocations[index].Range.End && allocations[index].Kind != NativeAllocationKind.Block &&
                value - allocations[index].Range.Start - allocations[index].HeaderBytes <= MaxStartOffset
                ? index
                : -1;
        }

        foreach ((_, _, ulong[] registers) in threads)
        {
            foreach (ulong value in registers)
            {
                if (Find(value) is var index and >= 0)
                {
                    words[index]++;
                }
            }
        }

        void Hit(ulong at, ulong value, int index)
        {
            if (allocations[index].Range.Contains(at))
            {
                return;
            }

            foreach ((AddressRange stack, ulong stackPointer, _) in threads)
            {
                if (stack.Contains(at))
                {
                    if (at < stackPointer)
                    {
                        return;
                    }

                    words[index]++;
                    return;
                }
            }

            if (heap?.GetSegmentByAddress(at) is not null)
            {
                if (holds is null || lookups++ >= MaxObjectLookups)
                {
                    words[index]++;
                    return;
                }

                ClrObject holder = heap.FindPreviousObjectOnSegment(at + 1);
                if (!holder.IsValid || holder.IsFree || at >= holder.Address + holder.Size || !holds(holder))
                {
                    return;
                }

                words[index]++;
                if (value - allocations[index].Range.Start - allocations[index].HeaderBytes >= MaxHolderOffset)
                {
                    return;
                }

                List<ClrObject> list = holders[index] ??= [];
                if (list.Count < MaxHolders && !list.Contains(holder))
                {
                    list.Add(holder);
                }

                return;
            }

            if (gcMemory.Contains(at))
            {
                return;
            }

            words[index]++;
        }

        ulong scanned = 0;
        bool complete = true;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ScanChunkBytes);
        try
        {
            foreach (AddressRange part in held.Ranges)
            {
                for (ulong address = part.Start & ~7UL; address < part.End;)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (scanned >= maxBytes)
                    {
                        complete = false;
                        break;
                    }

                    int want = (int)Math.Min(ScanChunkBytes, part.End - address);
                    int got = read(address, buffer.AsSpan(0, want));
                    if (got <= 0)
                    {
                        break;
                    }

                    scanned += (ulong)got;
                    ReadOnlySpan<byte> bytes = buffer.AsSpan(0, got & ~7);
                    for (int offset = 0; offset < bytes.Length; offset += 8)
                    {
                        ulong value = BinaryPrimitives.ReadUInt64LittleEndian(bytes[offset..]);
                        if (value - low < high - low && Find(value) is var index and >= 0)
                        {
                            Hit(address + (ulong)offset, value, index);
                        }
                    }

                    address += (ulong)Math.Max(8, got & ~7);
                }

                if (!complete)
                {
                    break;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return new(allocations, [.. Enumerable.Range(0, count).Select(i => new NativeAllocationReferences(words[i], holders[i] ?? []))], scanned, complete);
    }

    /// <summary>
    /// The bytes glibc mapped for the chunk that starts with <paramref name="header"/>, or null when it is not a chunk
    /// malloc mapped by itself. glibc maps whole pages; the header records their size (glibc 2.39), or 16 bytes less (the
    /// glibc of Ubuntu 26.04).
    /// </summary>
    internal static ulong? MappedChunkSize(ReadOnlySpan<byte> header, ulong pageSize)
    {
        ulong previous = BinaryPrimitives.ReadUInt64LittleEndian(header);
        ulong size = BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
        ulong bytes = size & ~ChunkFlags;
        ulong mapped = (bytes + pageSize - 1) & ~(pageSize - 1);
        return previous == 0 && (size & ChunkFlags) == IsMmapped && mapped >= MinMappedChunk && bytes % ChunkHeaderBytes == 0 && mapped - bytes <= ChunkHeaderBytes
            ? mapped
            : null;
    }

    internal static void ByAllocationBase(AddressRange range, IReadOnlyList<MapRegion> regions, ReadMemory read, List<NativeAllocation> allocations)
    {
        void Add(AddressRange piece, ulong allocationBase)
        {
            Span<byte> header = stackalloc byte[HeapBlockHeaderBytes];
            // A heap's large block records its committed bytes, all of the piece, and its reserved bytes, all of the
            // allocation the piece belongs to; the heap puts the block at a random place in it.
            bool heapBlock = read(piece.Start, header) == HeapBlockHeaderBytes &&
                BinaryPrimitives.ReadUInt64LittleEndian(header) != 0 &&
                BinaryPrimitives.ReadUInt64LittleEndian(header[8..]) != 0 &&
                BinaryPrimitives.ReadUInt64LittleEndian(header[HeapBlockCommitted..]) == piece.Length &&
                BinaryPrimitives.ReadUInt64LittleEndian(header[HeapBlockReserved..]) == Reserved(regions, allocationBase);
            allocations.Add(new(piece, heapBlock ? NativeAllocationKind.HeapBlock : NativeAllocationKind.AddressSpace));
        }

        int first = FirstRegionEndingAfter(regions, range.Start);
        AddressRange? current = null;
        ulong currentBase = 0;
        for (int i = first; i < regions.Count && regions[i].Range.Start < range.End; i++)
        {
            MapRegion region = regions[i];
            var piece = new AddressRange(Math.Max(region.Range.Start, range.Start), Math.Min(region.Range.End, range.End));
            if (piece.Length == 0)
            {
                continue;
            }

            if (current is { } open && region.AllocationBase == currentBase && open.End == piece.Start)
            {
                current = open with { End = piece.End };
                continue;
            }

            if (current is { } done)
            {
                Add(done, currentBase);
            }

            (current, currentBase) = (piece, region.AllocationBase);
        }

        if (current is { } last)
        {
            Add(last, currentBase);
        }
    }

    /// <summary>The bytes of address space reserved at <paramref name="allocationBase"/>, committed or not.</summary>
    private static ulong Reserved(IReadOnlyList<MapRegion> regions, ulong allocationBase)
    {
        ulong end = allocationBase;
        for (int i = FirstRegionEndingAfter(regions, allocationBase); i < regions.Count && regions[i].AllocationBase == allocationBase && regions[i].Range.Start == end; i++)
        {
            end = regions[i].Range.End;
        }

        return end - allocationBase;
    }

    private static int FirstRegionEndingAfter(IReadOnlyList<MapRegion> regions, ulong address)
    {
        int low = 0, high = regions.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (regions[middle].Range.End <= address)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    internal static void ByMappedChunks(AddressRange range, ReadMemory read, ulong pageSize, List<NativeAllocation> allocations)
    {
        Span<byte> header = stackalloc byte[ChunkHeaderBytes];
        ulong address = range.Start, rest = range.Start;
        while (address < range.End && range.End - address >= ChunkHeaderBytes)
        {
            if (read(address, header) == ChunkHeaderBytes && MappedChunkSize(header, pageSize) is { } size && size <= range.End - address)
            {
                if (rest < address)
                {
                    allocations.Add(new(new(rest, address), NativeAllocationKind.Block));
                }

                allocations.Add(new(new(address, address + size), NativeAllocationKind.MallocMapped));
                address += size;
                rest = address;
            }
            else
            {
                address = (address | (pageSize - 1)) + 1;
            }
        }

        if (rest < range.End)
        {
            allocations.Add(new(new(rest, range.End), NativeAllocationKind.Block));
        }
    }
}
