// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

/// <summary>
/// Before .NET 11 the runtime does not say where in its native thread object it caches a thread's stack base and
/// limit, so the heap graph searches for them; a wrong offset would end stack scans early and make live objects look dead.
/// </summary>
public sealed class CachedStackBoundsTests
{
    private const ulong Threads = 0x7f00_0000_0000;
    private const int ThreadBytes = 0x1000;
    private const int Offset = 120;
    private const ulong Page = 4096;

    [Fact]
    public void The_only_offset_that_holds_each_stack_around_its_pointer_is_found()
    {
        var (memory, threads) = Stacks(3);

        Assert.Equal(Offset, HeapGraph.ScanCachedStackBounds(memory, threads));
    }

    [Fact]
    public void A_thread_on_another_stack_or_with_no_bounds_yet_does_not_hide_the_offset()
    {
        var (memory, threads) = Stacks(5);
        threads[1] = (threads[1].ThreadAddress, 0x10_0000);
        memory.Word(threads[2].ThreadAddress + Offset, 0);
        memory.Word(threads[2].ThreadAddress + Offset + 8, 0);

        Assert.Equal(Offset, HeapGraph.ScanCachedStackBounds(memory, threads));
    }

    [Fact]
    public void Half_the_stack_pointers_outside_their_bounds_are_too_many()
    {
        var (memory, threads) = Stacks(4);
        threads[0] = (threads[0].ThreadAddress, 0x10_0000);
        threads[1] = (threads[1].ThreadAddress, 0x10_0000);

        Assert.Null(HeapGraph.ScanCachedStackBounds(memory, threads));
    }

    [Theory]
    [InlineData(0x7e00_0010_0100UL, 0x7e00_0000_0000UL)]
    [InlineData(0x7e00_0010_0000UL, 0x7e00_0000_0100UL)]
    [InlineData(0x7e00_0000_0000UL, 0x7e00_0010_0000UL)]
    [InlineData(0x7e00_0010_0000UL, 0x7e00_0010_0000UL)]
    [InlineData(0x7e00_0400_1000UL, 0x7e00_0000_0000UL)]
    public void One_thread_whose_words_are_no_stack_bounds_rules_the_offset_out(ulong stackBase, ulong stackLimit)
    {
        var (memory, threads) = Stacks(3);
        memory.Word(threads[2].ThreadAddress + Offset, stackBase);
        memory.Word(threads[2].ThreadAddress + Offset + 8, stackLimit);

        Assert.Null(HeapGraph.ScanCachedStackBounds(memory, threads));
    }

    [Fact]
    public void Two_offsets_that_fit_leave_the_bounds_unknown()
    {
        var (memory, threads) = Stacks(3);
        foreach ((ulong thread, _) in threads)
        {
            memory.Word(thread + 400, memory.ReadPointer(thread + Offset));
            memory.Word(thread + 408, memory.ReadPointer(thread + Offset + 8));
        }

        Assert.Null(HeapGraph.ScanCachedStackBounds(memory, threads));
    }

    [Fact]
    public void A_thread_object_the_dump_lacks_leaves_the_bounds_unknown()
    {
        var (memory, threads) = Stacks(3);
        threads.Add((0x10_0000, 0x7e00_0000_8000));

        Assert.Null(HeapGraph.ScanCachedStackBounds(memory, threads));
    }

    [Fact]
    public void No_thread_leaves_the_bounds_unknown()
    {
        var (memory, _) = Stacks(1);

        Assert.Null(HeapGraph.ScanCachedStackBounds(memory, []));
    }

    // Threads whose native objects hold, at Offset, a 1 MiB stack's base then its limit, with the stack pointer inside.
    private static (FakeMemory Memory, List<(ulong ThreadAddress, ulong StackPointer)> Threads) Stacks(int count)
    {
        var memory = new FakeMemory(Threads, count * ThreadBytes);
        List<(ulong ThreadAddress, ulong StackPointer)> threads = [];
        for (int i = 0; i < count; i++)
        {
            ulong thread = Threads + (ulong)(i * ThreadBytes);
            ulong stackLimit = 0x7e00_0000_0000 + ((ulong)i * 0x20_0000);
            ulong stackBase = stackLimit + (256 * Page);
            memory.Word(thread + Offset, stackBase);
            memory.Word(thread + Offset + 8, stackLimit);
            threads.Add((thread, stackBase - 0x2a0));
        }

        return (memory, threads);
    }
}
