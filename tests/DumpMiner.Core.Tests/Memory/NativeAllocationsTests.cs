// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Rules;
using DumpMiner.Tests.TestSupport;

namespace DumpMiner.Tests.Memory;

public sealed class NativeAllocationsTests
{
    private const ulong Page = 0x1000;

    [Theory]
    [InlineData(0UL, 0x401002UL, 0x401000UL)] // A 4 MiB buffer malloc mapped by itself, as glibc 2.39 records it.
    [InlineData(0UL, 0x400FF2UL, 0x401000UL)] // The same, as the glibc of Ubuntu 26.04 records it: 16 bytes less.
    [InlineData(0UL, 0x400FE2UL, null)] // 32 bytes less than whole pages.
    [InlineData(0UL, 0x20002UL, 0x20000UL)] // 128 KiB, glibc's first mmap threshold.
    [InlineData(0UL, 0x1F002UL, null)] // Smaller than any chunk glibc maps by itself.
    [InlineData(0UL, 0x401003UL, null)] // Also marked as in use by the previous chunk: an arena's chunk, not a mapped one.
    [InlineData(0UL, 0x401006UL, null)] // Also marked as of a thread's arena.
    [InlineData(0UL, 0x401000UL, null)] // Not marked as mapped.
    [InlineData(0x10UL, 0x401002UL, null)] // A mapped chunk has no previous chunk.
    [InlineData(0UL, 0x400802UL, null)] // Not a whole number of pages.
    [InlineData(0UL, 0x400FF8UL | 0x2, null)] // Not a multiple of 16 bytes.
    public void A_chunk_malloc_mapped_by_itself_is_told_by_its_header(ulong previous, ulong size, ulong? expected)
    {
        byte[] header = new byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(header, previous);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), size);

        Assert.Equal(expected, NativeAllocations.MappedChunkSize(header, Page));
    }

    [Fact]
    public void Native_memory_under_glibc_splits_at_the_chunks_malloc_mapped_by_itself()
    {
        // A page of other data, chunks of 132 and 128 KiB, a page of other data, then a header that claims more than is left.
        const ulong Start = 0x10_0000;
        var memory = new byte[0x70000];
        Header(memory, 0x1000, 0x21000);
        Header(memory, 0x22000, 0x1FFF0); // As newer glibc records it: 16 bytes less than the pages it maps.
        Header(memory, 0x43000, 0x40000);
        var allocations = new List<NativeAllocation>();

        NativeAllocations.ByMappedChunks(new(Start, Start + (ulong)memory.Length), Reader(Start, memory), Page, allocations);

        Assert.Equal(
            [
                new(new(Start, Start + 0x1000), NativeAllocationKind.Block),
                new(new(Start + 0x1000, Start + 0x22000), NativeAllocationKind.MallocMapped),
                new(new(Start + 0x22000, Start + 0x42000), NativeAllocationKind.MallocMapped),
                new NativeAllocation(new(Start + 0x42000, Start + 0x70000), NativeAllocationKind.Block),
            ],
            allocations);
    }

    [Fact]
    public void Native_memory_on_Windows_splits_where_the_allocation_base_changes()
    {
        MapRegion[] regions =
        [
            new(new(0x1_0000, 0x1_1000), true, RegionBacking.Private, 0x1_0000, null),
            new(new(0x1_1000, 0x1_4000), true, RegionBacking.Private, 0x1_0000, null),
            new(new(0x2_0000, 0x2_5000), true, RegionBacking.Private, 0x2_0000, null),
            new(new(0x2_5000, 0x2_6000), true, RegionBacking.Private, 0x2_5000, null),
            new(new(0x3_0000, 0x3_8000), true, RegionBacking.Private, 0x3_0000, null),
        ];
        var allocations = new List<NativeAllocation>();

        // The block starts inside the first allocation and ends inside the last, which it clips.
        NativeAllocations.ByAllocationBase(new(0x1_2000, 0x3_4000), regions, Reader(0, new byte[0x4_0000]), allocations);

        Assert.Equal(
            [
                new(new(0x1_2000, 0x1_4000), NativeAllocationKind.AddressSpace),
                new(new(0x2_0000, 0x2_5000), NativeAllocationKind.AddressSpace),
                new(new(0x2_5000, 0x2_6000), NativeAllocationKind.AddressSpace),
                new NativeAllocation(new(0x3_0000, 0x3_4000), NativeAllocationKind.AddressSpace),
            ],
            allocations);
    }

    [Fact]
    public void A_Windows_heap_s_large_block_is_told_by_the_sizes_its_header_records()
    {
        // As in the corpus leak: a heap reserves 0x41_1000 bytes for a 4 MiB block, commits 0x40_1000 of them at a random
        // place, and starts them with a header that links the block to the heap's others and records both sizes.
        const ulong Reserve = 0x100_0000, Block = Reserve + 0xF000;
        MapRegion[] regions =
        [
            new(new(Reserve, Block), false, RegionBacking.Private, Reserve, null),
            new(new(Block, Block + 0x40_1000), true, RegionBacking.Private, Reserve, null),
            new(new(Block + 0x40_1000, Reserve + 0x41_1000), false, RegionBacking.Private, Reserve, null),
            new(new(0x200_0000, 0x240_1000), true, RegionBacking.Private, 0x200_0000, null),
        ];
        var memory = new byte[0x200_0000 + 0x1000];
        Word(memory, (int)Block, 0x7_0000_0110); // The next block, here the list's head in the heap.
        Word(memory, (int)Block + 8, 0x7_0000_0110);
        Word(memory, (int)Block + 0x20, 0x40_1000);
        Word(memory, (int)Block + 0x28, 0x41_1000);
        Word(memory, 0x200_0000, 0x7_0000_0110); // Links, but sizes that do not match: memory a program reserved itself.
        Word(memory, 0x200_0008, 0x7_0000_0110);
        Word(memory, 0x200_0020, 0x40_1000);
        Word(memory, 0x200_0028, 0x41_0000);
        var allocations = new List<NativeAllocation>();

        NativeAllocations.ByAllocationBase(new(Block, Block + 0x40_1000), regions, Reader(0, memory), allocations);
        NativeAllocations.ByAllocationBase(new(0x200_0000, 0x240_1000), regions, Reader(0, memory), allocations);

        Assert.Equal(
            [
                new(new(Block, Block + 0x40_1000), NativeAllocationKind.HeapBlock),
                new NativeAllocation(new(0x200_0000, 0x240_1000), NativeAllocationKind.AddressSpace),
            ],
            allocations);
        Assert.Equal([0x40UL, 0], allocations.Select(static a => a.HeaderBytes));
    }

    [Fact]
    public void Links_into_an_allocator_s_header_do_not_keep_an_allocation()
    {
        // Two large blocks of a Windows heap, linked to each other at their starts. Only a pointer to the second's
        // memory, past its header, holds it.
        const ulong Base = 0x10_0000;
        var memory = new byte[0x5000];
        NativeAllocation[] allocations =
        [
            new(new(Base + 0x1000, Base + 0x2000), NativeAllocationKind.HeapBlock),
            new(new(Base + 0x3000, Base + 0x4000), NativeAllocationKind.HeapBlock),
        ];
        Word(memory, 0x1000, Base + 0x3000);
        Word(memory, 0x3008, Base + 0x1000);
        Word(memory, 0x4800, Base + 0x3040);

        NativeAllocationScan scan = NativeAllocations.Scan(
            allocations,
            AddressRanges.From([new(Base, Base + (ulong)memory.Length)]),
            gcMemory: AddressRanges.From([]),
            Reader(Base, memory),
            threads: [],
            heap: null,
            holds: null,
            maxBytes: ulong.MaxValue,
            TestContext.Current.CancellationToken);

        Assert.Equal([0, 1], scan.References.Select(static r => r.Words));
    }

    [Fact]
    public void Only_a_word_that_points_to_its_start_keeps_an_allocation()
    {
        // Three allocations of 16 KiB behind glibc's 16-byte header. The program got the address past the header; an
        // aligned allocation hands out one up to a page further. A value deeper in, as a hash code that looks like an
        // address, cannot free the allocation.
        const ulong Base = 0x10_0000;
        var memory = new byte[0x10000];
        NativeAllocation[] allocations =
        [
            new(new(Base + 0x1000, Base + 0x5000), NativeAllocationKind.MallocMapped),
            new(new(Base + 0x5000, Base + 0x9000), NativeAllocationKind.MallocMapped),
            new(new(Base + 0x9000, Base + 0xD000), NativeAllocationKind.MallocMapped),
        ];
        Word(memory, 0xE000, Base + 0x1010);
        Word(memory, 0xE008, Base + 0x5010 + NativeAllocations.MaxStartOffset);
        Word(memory, 0xE010, Base + 0x9011 + NativeAllocations.MaxStartOffset);
        Word(memory, 0xE018, Base + 0xC2A3);

        NativeAllocationScan scan = NativeAllocations.Scan(
            allocations,
            AddressRanges.From([new(Base, Base + (ulong)memory.Length)]),
            gcMemory: AddressRanges.From([]),
            Reader(Base, memory),
            threads: [],
            heap: null,
            holds: null,
            maxBytes: ulong.MaxValue,
            TestContext.Current.CancellationToken);

        Assert.Equal([1, 1, 0], scan.References.Select(static r => r.Words));
    }

    [Fact]
    public void Bytes_the_GC_left_behind_its_objects_do_not_keep_an_allocation()
    {
        // Two allocations, each pointed to once: the first from the GC's memory, as the bytes of a dead object a
        // compacting GC left past the objects it kept, the second from native memory.
        const ulong Base = 0x10_0000;
        var memory = new byte[0x8000];
        NativeAllocation[] allocations =
        [
            new(new(Base + 0x1000, Base + 0x2000), NativeAllocationKind.MallocMapped),
            new(new(Base + 0x3000, Base + 0x4000), NativeAllocationKind.MallocMapped),
        ];
        Word(memory, 0x6010, Base + 0x1010);
        Word(memory, 0x5010, Base + 0x3010);

        NativeAllocationScan scan = NativeAllocations.Scan(
            allocations,
            AddressRanges.From([new(Base, Base + (ulong)memory.Length)]),
            gcMemory: AddressRanges.From([new(Base + 0x6000, Base + 0x8000)]),
            Reader(Base, memory),
            threads: [],
            heap: null,
            holds: null,
            maxBytes: ulong.MaxValue,
            TestContext.Current.CancellationToken);

        Assert.Equal([0, 1], scan.References.Select(static r => r.Words));
    }

    [Fact]
    public void An_allocation_is_lost_when_only_its_own_words_and_returned_calls_point_into_it()
    {
        // Five allocations of a page each: three malloc mapped, an arena that is not split and address space reserved by
        // itself; and one thread's stack, its pointer halfway.
        const ulong Base = 0x10_0000;
        const ulong Stack = Base + 0x10_000, StackPointer = Stack + 0x800;
        var memory = new byte[0x11000];
        NativeAllocation[] allocations =
        [
            new(new(Base + 0x1000, Base + 0x2000), NativeAllocationKind.MallocMapped),
            new(new(Base + 0x3000, Base + 0x4000), NativeAllocationKind.MallocMapped),
            new(new(Base + 0x5000, Base + 0x6000), NativeAllocationKind.MallocMapped),
            new(new(Base + 0x7000, Base + 0x8000), NativeAllocationKind.Block),
            new(new(Base + 0x9000, Base + 0xA000), NativeAllocationKind.AddressSpace),
        ];
        Word(memory, 0x1008, Base + 0x1100); // The first allocation points into itself.
        Word(memory, 0x10100, Base + 0x1010); // A call that returned left a pointer to it below the stack pointer.
        Word(memory, 0x10900, Base + 0x3010); // A live stack slot points into the second.
        (AddressRange, ulong, ulong[])[] threads = [(new(Stack, Stack + 0x1000), StackPointer, [0, Base + 0x5fff])]; // A register points into the third.

        NativeAllocationScan scan = NativeAllocations.Scan(
            allocations,
            AddressRanges.From([new(Base, Base + (ulong)memory.Length)]),
            gcMemory: AddressRanges.From([]),
            Reader(Base, memory),
            threads,
            heap: null,
            holds: null,
            maxBytes: ulong.MaxValue,
            TestContext.Current.CancellationToken);

        Assert.True(scan.Complete);
        Assert.Equal((ulong)memory.Length, scan.ScannedBytes);
        // Nothing points into the arena or the address space either, but only what an allocator handed out is lost.
        Assert.Equal([0, 1, 1, 0, 0], scan.References.Select(static r => r.Words));
        (IReadOnlyList<NativeAllocation> lost, ulong bytes, string text, string? exactText) = NativeMemoryRule.LostAllocations(scan);
        Assert.Equal([allocations[0]], lost);
        Assert.Equal((0x1000UL, "1 allocation of 4.0 KiB", "1 allocation of 4,096 bytes"), (bytes, text, exactText));
    }

    [Fact]
    public void A_scan_that_reaches_its_limit_says_it_is_incomplete()
    {
        // Two ranges of 8 KiB; the scan reads whole ranges up to 1 MiB at a time, so it stops after the first.
        const ulong Base = 0x10_0000;
        var memory = new byte[0x6000];
        NativeAllocation[] allocations = [new(new(Base, Base + 0x1000), NativeAllocationKind.MallocMapped)];

        NativeAllocationScan scan = NativeAllocations.Scan(
            allocations,
            AddressRanges.From([new(Base, Base + 0x2000), new(Base + 0x4000, Base + 0x6000)]),
            gcMemory: AddressRanges.From([]),
            Reader(Base, memory),
            threads: [],
            heap: null,
            holds: null,
            maxBytes: 0x2000,
            TestContext.Current.CancellationToken);

        Assert.False(scan.Complete);
        Assert.Equal(0x2000UL, scan.ScannedBytes);
    }

    private static void Header(byte[] memory, int offset, ulong size)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(offset), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(offset + 8), size | 0x2);
    }

    private static void Word(byte[] memory, int offset, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(offset), value);

    private static ReadMemory Reader(ulong start, byte[] memory) => new RangeMemory(new() { [start] = memory }).Read;
}
