// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ExceptionStackTests
{
    // Two frames as .NET 10 records them after its header: instruction, stack pointer, method descriptor, flags.
    private static readonly ulong[] Recorded = [2, 0x7000, 0x1010, 0x8000, 0xA0, 0, 0x2020, 0x8040, 0xB0, 0];

    [Theory]
    [InlineData(0x1010, 0x8000, 0xA0)]
    [InlineData(0x2020, 0x8040, 0xB0)]
    // The return address of a call, moved back into the call.
    [InlineData(0x201F, 0x8040, 0xB0)]
    // Recursion runs the same instruction at another stack pointer.
    [InlineData(0x1010, 0x8040, 0)]
    [InlineData(0x3030, 0x8000, 0)]
    public void A_frames_method_descriptor_is_the_one_recorded_with_its_instruction_and_stack_pointer(ulong ip, ulong sp, ulong methodDesc) =>
        Assert.Equal(methodDesc, ExceptionStack.MethodDescOf(Recorded, ip, sp));

    [Fact]
    public void A_stack_the_dump_cuts_short_gives_no_method_descriptor()
    {
        Assert.Equal(0UL, ExceptionStack.MethodDescOf([], 0x1010, 0x8000));
        Assert.Equal(0UL, ExceptionStack.MethodDescOf([1, 0x7000, 0x1010, 0x8000], 0x1010, 0x8000));
    }
}
