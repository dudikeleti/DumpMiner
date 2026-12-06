// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Analysis;

public sealed class ThreadControlBlockTests
{
    private const ulong Start = 0x7f00_0000_0000;
    private const int Page = 4096;

    [Fact]
    public void The_first_aligned_word_that_holds_its_address_twice_is_the_control_block()
    {
        var memory = new Memory(Start, 4 * Page);
        ulong block = Start + (2 * Page) + 0x40;
        memory.ControlBlock(block);

        Assert.Equal(block, HeapGraph.FindThreadControlBlock(memory, Start + 0x18));
    }

    [Fact]
    public void A_word_that_holds_its_address_once_or_off_alignment_is_stack_data()
    {
        var memory = new Memory(Start, 4 * Page);
        memory.Word(Start + 0x400, Start + 0x400);
        memory.Word(Start + 0x808, Start + 0x808);
        memory.Word(Start + 0x818, Start + 0x808);
        ulong block = Start + (3 * Page);
        memory.ControlBlock(block);

        Assert.Equal(block, HeapGraph.FindThreadControlBlock(memory, Start));
    }

    [Fact]
    public void The_search_starts_past_the_stack_pointer()
    {
        var memory = new Memory(Start, 2 * Page);
        memory.ControlBlock(Start + 0x100);
        ulong block = Start + Page + 0x80;
        memory.ControlBlock(block);

        Assert.Equal(block, HeapGraph.FindThreadControlBlock(memory, Start + 0x100));
    }

    [Fact]
    public void A_block_in_the_last_bytes_of_memory_read_from_mid_page_is_found()
    {
        var memory = new Memory(Start, 2 * Page);
        ulong block = Start + (2 * Page) - 0x40;
        memory.ControlBlock(block);

        Assert.Equal(block, HeapGraph.FindThreadControlBlock(memory, Start + 0x7a8));
    }

    [Fact]
    public void No_block_before_memory_ends_means_the_stack_end_is_unknown()
    {
        var memory = new Memory(Start, 2 * Page);

        Assert.Equal(0UL, HeapGraph.FindThreadControlBlock(memory, Start + 0x10));
    }

    /// <summary>One region of readable memory, zeroed but for the words a test writes.</summary>
    private sealed class Memory(ulong start, int length) : IMemoryReader
    {
        private readonly byte[] _bytes = new byte[length];

        public int PointerSize => 8;

        public void Word(ulong address, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(_bytes.AsSpan((int)(address - start)), value);

        public void ControlBlock(ulong address)
        {
            Word(address, address);
            Word(address + 8, address + 0x1000);
            Word(address + 16, address);
        }

        public int Read(ulong address, Span<byte> buffer)
        {
            if (address < start || address >= start + (ulong)_bytes.Length)
            {
                return 0;
            }

            ReadOnlySpan<byte> available = _bytes.AsSpan((int)(address - start));
            int count = Math.Min(available.Length, buffer.Length);
            available[..count].CopyTo(buffer);
            return count;
        }

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged
        {
            value = default;
            return Read(address, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1))) == Unsafe.SizeOf<T>();
        }

        public T Read<T>(ulong address)
            where T : unmanaged => Read(address, out T value) ? value : default;

        public bool ReadPointer(ulong address, out ulong value) => Read(address, out value);

        public ulong ReadPointer(ulong address) => Read<ulong>(address);
    }
}
