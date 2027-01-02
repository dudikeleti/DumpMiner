// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Native;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Native;

public sealed class SignalStackTests
{
    private const ulong Stack = 0x7f00_0000_0000;
    private const int Size = 0x4000;
    private const ulong OwnBase = 0x7fff_0000_0000;
    private const ulong MaxOwn = 8 * 1024 * 1024;
    private const ulong Interrupted = OwnBase - 0x2468;

    [Theory]
    [InlineData(Architecture.X64, 160)]
    [InlineData(Architecture.Arm64, 432)]
    public void The_registers_the_kernel_saved_say_where_the_thread_was_interrupted(Architecture architecture, int stackPointerOffset)
    {
        // On a page boundary of the search, which reads the stack a page at a time.
        foreach (ulong at in new ulong[] { Stack + 0x1400, Stack + 0x2000 - 0x10, Stack + Size - 0x300 })
        {
            var memory = new FakeMemory(Stack, Size);
            SignalContext(memory, at, stackPointerOffset, Interrupted);

            Assert.Equal(new SignalStack(Stack + Size, Interrupted), SignalStack.Find(memory, architecture, Stack + 0x838, OwnBase, MaxOwn));
        }
    }

    [Fact]
    public void A_handler_that_was_interrupted_itself_is_passed_over()
    {
        var memory = new FakeMemory(Stack, Size);
        SignalContext(memory, Stack + 0x1000, 160, Stack + 0x1800);
        SignalContext(memory, Stack + 0x3000, 160, Interrupted);

        Assert.Equal(new SignalStack(Stack + Size, Interrupted), SignalStack.Find(memory, Architecture.X64, Stack + 0x800, OwnBase, MaxOwn));
    }

    [Theory]
    [InlineData(OwnBase + 0x10)]
    [InlineData(OwnBase - MaxOwn - 0x10)]
    [InlineData(0UL)]
    public void A_stack_pointer_outside_the_threads_own_stack_is_none_that_was_interrupted(ulong stackPointer)
    {
        var memory = new FakeMemory(Stack, Size);
        SignalContext(memory, Stack + 0x1000, 160, stackPointer);

        Assert.Null(SignalStack.Find(memory, Architecture.X64, Stack + 0x800, OwnBase, MaxOwn));
    }

    [Fact]
    public void Bounds_of_another_stack_and_an_unknown_architecture_find_nothing()
    {
        var memory = new FakeMemory(Stack, Size);
        SignalContext(memory, Stack + 0x1000, 160, Interrupted);

        Assert.Null(SignalStack.Find(memory, Architecture.X86, Stack + 0x800, OwnBase, MaxOwn));
        memory.Word(Stack + 0x1000 + 16, Stack + 0x900);
        Assert.Null(SignalStack.Find(memory, Architecture.X64, Stack + 0x800, OwnBase, MaxOwn));
    }

    private static void SignalContext(FakeMemory memory, ulong at, int stackPointerOffset, ulong stackPointer)
    {
        memory.Word(at + 16, Stack);
        memory.Word(at + 32, Size);
        memory.Word(at + (ulong)stackPointerOffset, stackPointer);
    }
}
