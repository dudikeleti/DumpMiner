// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

/// <summary>Where a stub precode keeps its method desc, read from the stub's first instruction.</summary>
public sealed class ClrCodeTests
{
    private const ulong Stub = 0x7F3A_5E65_0018;

    [Fact]
    public void An_x64_stub_loads_its_method_desc_relative_to_its_next_instruction()
    {
        // mov r10, [rip+0x3FF9]; jmp [rip+0x3FFA], as a .NET 11 stub precode reads in a dump.
        byte[] code = [0x4C, 0x8B, 0x15, 0xF9, 0x3F, 0x00, 0x00, 0xFF, 0x25, 0xFA, 0x3F, 0x00, 0x00];

        Assert.Equal(Stub + 0x4000, ClrCode.MethodDescSlot(Architecture.X64, Stub, code));
    }

    [Fact]
    public void An_x64_displacement_is_signed()
    {
        byte[] code = [0x4C, 0x8B, 0x15, 0xF9, 0xFF, 0xFF, 0xFF];

        Assert.Equal(Stub, ClrCode.MethodDescSlot(Architecture.X64, Stub, code));
    }

    [Theory]
    [InlineData(0x5802000Au, 0x4000L)]
    [InlineData(0x58FFFFEAu, -4L)]
    public void An_arm64_stub_loads_its_method_desc_from_a_literal_in_words(uint ldr, long offset)
    {
        Assert.Equal((ulong)((long)Stub + offset), ClrCode.MethodDescSlot(Architecture.Arm64, Stub, BitConverter.GetBytes(ldr)));
    }

    [Theory]
    [InlineData(Architecture.X64, new byte[] { 0x49, 0x8B, 0x15, 0xF9, 0x3F, 0x00, 0x00 })]
    [InlineData(Architecture.X64, new byte[] { 0x4C, 0x8B, 0x15 })]
    [InlineData(Architecture.Arm64, new byte[] { 0x09, 0x00, 0x02, 0x58 })]
    [InlineData(Architecture.X86, new byte[] { 0x4C, 0x8B, 0x15, 0xF9, 0x3F, 0x00, 0x00 })]
    public void Other_code_is_no_stub(Architecture architecture, byte[] code)
    {
        Assert.Null(ClrCode.MethodDescSlot(architecture, Stub, code));
    }
}
