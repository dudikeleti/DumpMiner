// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Native;

namespace DumpMiner.Tests.Native;

public sealed class SavedContextTests
{
    // CONTEXT_AMD64 | CONTEXT_CONTROL | CONTEXT_INTEGER | CONTEXT_SEGMENTS | CONTEXT_FLOATING_POINT, as Windows saves it for an exception.
    private const uint ContextAll = 0x10001f;

    [Fact]
    public void A_windows_context_gives_the_integer_registers_in_their_order_and_the_instruction_pointer()
    {
        byte[] context = Context(ContextAll);

        X64Registers registers = Assert.IsType<X64Registers>(SavedContext.FromContext(context));

        Assert.Equal(0x7fff_c03c_bdbful, registers.Rip);
        Assert.True(registers.RipIsExact);
        for (int i = 0; i < X64Registers.Count; i++)
        {
            Assert.True(registers.TryGet(i, out ulong value));
            Assert.Equal(0x1000ul + (ulong)i, value);
        }

        Assert.Equal(0x1000ul + X64Registers.Rsp, registers.StackPointer);
    }

    [Fact]
    public void A_context_of_another_architecture_or_cut_short_gives_no_registers()
    {
        Assert.Null(SavedContext.FromContext(Context(0x10001f & ~0x100000u)));
        Assert.Null(SavedContext.FromContext(Context(ContextAll).AsSpan(0, SavedContext.ContextSize - 1)));
    }

    // CONTEXT on x64: ContextFlags at 0x30, Rax to R15 from 0x78, Rip at 0xf8.
    private static byte[] Context(uint flags)
    {
        byte[] context = new byte[SavedContext.ContextSize];
        BinaryPrimitives.WriteUInt32LittleEndian(context.AsSpan(0x30), flags);
        for (int i = 0; i < X64Registers.Count; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(context.AsSpan(0x78 + (i * 8)), 0x1000ul + (ulong)i);
        }

        BinaryPrimitives.WriteUInt64LittleEndian(context.AsSpan(0xf8), 0x7fff_c03c_bdbf);
        return context;
    }
}
