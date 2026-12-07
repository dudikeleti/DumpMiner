// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ThreadControlBlockTests
{
    private const ulong Start = 0x7f00_0000_0000;
    private const int Page = 4096;

    [Fact]
    public void The_first_aligned_word_that_holds_its_address_twice_is_the_control_block()
    {
        var memory = new FakeMemory(Start, 4 * Page);
        ulong block = Start + (2 * Page) + 0x40;
        ControlBlock(memory, block);

        Assert.Equal(block, HeapGraph.FindThreadControlBlock(memory, Start + 0x18));
    }

    [Fact]
    public void A_word_that_holds_its_address_once_or_off_alignment_is_stack_data()
    {
        var memory = new FakeMemory(Start, 4 * Page);
        memory.Word(Start + 0x400, Start + 0x400);
        memory.Word(Start + 0x808, Start + 0x808);
        memory.Word(Start + 0x818, Start + 0x808);
        ulong block = Start + (3 * Page);
        ControlBlock(memory, block);

        Assert.Equal(block, HeapGraph.FindThreadControlBlock(memory, Start));
    }

    [Fact]
    public void The_search_starts_past_the_stack_pointer()
    {
        var memory = new FakeMemory(Start, 2 * Page);
        ControlBlock(memory, Start + 0x100);
        ulong block = Start + Page + 0x80;
        ControlBlock(memory, block);

        Assert.Equal(block, HeapGraph.FindThreadControlBlock(memory, Start + 0x100));
    }

    [Fact]
    public void A_block_in_the_last_bytes_of_memory_read_from_mid_page_is_found()
    {
        var memory = new FakeMemory(Start, 2 * Page);
        ulong block = Start + (2 * Page) - 0x40;
        ControlBlock(memory, block);

        Assert.Equal(block, HeapGraph.FindThreadControlBlock(memory, Start + 0x7a8));
    }

    [Fact]
    public void No_block_before_memory_ends_means_the_stack_end_is_unknown()
    {
        var memory = new FakeMemory(Start, 2 * Page);

        Assert.Equal(0UL, HeapGraph.FindThreadControlBlock(memory, Start + 0x10));
    }

    private static void ControlBlock(FakeMemory memory, ulong address)
    {
        memory.Word(address, address);
        memory.Word(address + 8, address + 0x1000);
        memory.Word(address + 16, address);
    }
}
