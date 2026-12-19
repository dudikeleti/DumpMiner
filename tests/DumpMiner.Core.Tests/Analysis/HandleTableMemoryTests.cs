// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Analysis;
using DumpMiner.Tests.TestSupport;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Analysis;

public sealed class HandleTableMemoryTests
{
    // A 64-bit segment laid out as a .NET 11 probe's was: block 1 strong, block 5 dependent with its data in block 4.
    private const ulong Segment = 0x7fe720830000;
    private const ulong Strong = Segment + 0x1380;
    private const ulong Dependent = Segment + 0x1bf8;
    private const ulong Primary = 0x7fda0dc03110;
    private const ulong Secondary = 0x7fda0dc03128;

    // handletablepriv.h: rgGeneration (4 bytes a block), rgAllocation (1 a block) and rgFreeMask (a bit a slot) come
    // first, so the block types start at 120 * 4 + 120 + 240 * 4 on 64-bit and 240 * 4 + 240 + 480 * 4 on 32-bit.
    [Theory]
    [InlineData(8, 120, 1560)]
    [InlineData(4, 240, 3120)]
    public void Block_types_follow_the_generations_allocation_chains_and_free_bits(int pointerSize, int blocks, ulong offset)
    {
        Assert.Equal(blocks, HandleTableMemory.BlocksPerSegment(pointerSize));
        Assert.Equal(offset, HandleTableMemory.BlockTypesOffset(pointerSize));
        Assert.True(offset + (2 * (ulong)blocks) <= HandleTableMemory.HeaderSize);
    }

    [Fact]
    public void A_handle_is_a_slot_of_its_block_and_holds_its_objects_address()
    {
        HandleSlot? slot = new HandleTableMemory(Table()).Slot(Strong, ClrHandleKind.Strong, Primary, 0);

        Assert.Equivalent(
            new HandleSlot
            {
                Segment = "0x7fe720830000",
                Index = 112,
                Block = 1,
                BlockType = 2,
                BlockTypeAddress = "0x7fe720830619",
                Value = "0x7fda0dc03110",
                DataBlock = null,
                DataSlot = null,
                DataValue = null,
            },
            slot);
    }

    // The data block keeps a slot for each handle of its block, at the same index: the dependent object.
    [Fact]
    public void A_dependent_handles_second_object_is_in_its_blocks_data_block()
    {
        HandleSlot? slot = new HandleTableMemory(Table()).Slot(Dependent, ClrHandleKind.Dependent, Primary, Secondary);

        Assert.NotNull(slot);
        Assert.Equal((383, 5, 6, 4), (slot.Index, slot.Block, slot.BlockType, slot.DataBlock));
        Assert.Equal(("0x7fe7208319f8", "0x7fda0dc03128"), (slot.DataSlot, slot.DataValue));
    }

    [Theory]
    [InlineData(Strong, ClrHandleKind.Strong, Secondary, 0ul)] // the slot holds another object
    [InlineData(Strong, ClrHandleKind.Pinned, Primary, 0ul)] // the block is of another kind
    [InlineData(Dependent, ClrHandleKind.Dependent, Primary, Primary)] // the data slot holds another object
    [InlineData(Segment + 0x0ff8, ClrHandleKind.Strong, Primary, 0ul)] // in the header
    [InlineData(Strong + 4, ClrHandleKind.Strong, Primary, 0ul)] // between slots
    [InlineData(0x7fe720840000 + 0x1380, ClrHandleKind.Strong, Primary, 0ul)] // a segment the dump lacks
    public void A_handle_the_memory_contradicts_is_not_described(ulong handle, ClrHandleKind kind, ulong target, ulong dependent) =>
        Assert.Null(new HandleTableMemory(Table()).Slot(handle, kind, target, dependent));

    [Fact]
    public void A_segment_lists_the_type_and_data_block_of_each_block()
    {
        HandleTableSegment? segment = new HandleTableMemory(Table()).Describe(Segment);

        Assert.NotNull(segment);
        Assert.Equal(120, segment.BlockTypes.Count);
        Assert.Equal([0, 2, 3, 1, 12, 6, 255], segment.BlockTypes.Take(7));
        Assert.Equal(4, segment.DataBlocks[5]);
        Assert.All(segment.DataBlocks.Where((_, block) => block != 5), d => Assert.Equal(255, d));
    }

    private static RangeMemory Table()
    {
        byte[] bytes = new byte[0x10000];
        byte[] types = [0, 2, 3, 1, 12, 6];
        bytes.AsSpan(1560, 120).Fill(0xFF);
        types.CopyTo(bytes.AsSpan(1560));
        bytes.AsSpan(1680, 120).Fill(0xFF);
        bytes[1680 + 5] = 4;
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(0x1380), Primary);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(0x1bf8), Primary);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(0x19f8), Secondary);
        return new RangeMemory(new Dictionary<ulong, byte[]> { [Segment] = bytes });
    }
}
