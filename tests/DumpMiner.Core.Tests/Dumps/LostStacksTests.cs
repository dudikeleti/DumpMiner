// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Dumps;
using DumpMiner.Tests.TestSupport;

namespace DumpMiner.Tests.Dumps;

public sealed class LostStacksTests
{
    private const ulong Start = 0x7FFF_0000_0000;
    private const int PageSize = 0x1000;
    private const ulong ReturnAddress = 0x7F00_1234;

    [Fact]
    public void A_stack_with_a_word_near_its_stack_pointer_is_there() =>
        Assert.False(LostStacks.IsLost(Stack(PageSize, word: 0x200), Start + 0x100, framePointer: 0));

    [Fact]
    public void A_stack_that_the_dump_lacks_is_lost() => Assert.True(LostStacks.IsLost(new RangeMemory([]), Start, framePointer: 0));

    [Theory]
    [InlineData(PageSize)]
    [InlineData(0x180)]
    public void A_stack_of_zeros_is_lost(int bytes) => Assert.True(LostStacks.IsLost(Stack(bytes, word: null), Start + 0x100, framePointer: 0));

    /// <summary>A method that takes a buffer of zeros from its stack keeps it at the stack pointer, and finds its frame through the frame pointer.</summary>
    [Fact]
    public void A_buffer_of_zeros_on_the_stack_is_no_lost_stack()
    {
        RangeMemory stack = Stack(4 * PageSize, word: (3 * PageSize) + 8);

        Assert.False(LostStacks.IsLost(stack, Start, Start + (3 * PageSize)));
        Assert.True(LostStacks.IsLost(stack, Start, Start + (2 * PageSize)));
    }

    /// <summary>A thread that overflowed its stack points into the page that ends it, which no dump holds.</summary>
    [Fact]
    public void A_stack_that_overflowed_is_there()
    {
        RangeMemory stack = Stack(PageSize, word: 0x18);

        Assert.False(LostStacks.IsLost(stack, Start - 0x20, Start + 0x10));
        Assert.True(LostStacks.IsLost(stack, Start - 0x20, framePointer: 0));
    }

    [Fact]
    public void Code_without_a_frame_pointer_keeps_other_values_there()
    {
        RangeMemory stack = Stack(2 * PageSize, word: PageSize + 8);

        Assert.True(LostStacks.IsLost(stack, Start, framePointer: 7));
        Assert.True(LostStacks.IsLost(stack, Start + 8, Start));
        Assert.True(LostStacks.IsLost(stack, Start, ulong.MaxValue));
    }

    private static RangeMemory Stack(int bytes, int? word)
    {
        byte[] memory = new byte[bytes];
        if (word is { } at)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(at), ReturnAddress);
        }

        return new RangeMemory(new() { [Start] = memory });
    }
}
