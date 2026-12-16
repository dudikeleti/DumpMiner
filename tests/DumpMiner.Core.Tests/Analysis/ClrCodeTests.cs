// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

/// <summary>Where a stub precode keeps its data, read from the instruction that loads its secret parameter, and the method desc in it.</summary>
public sealed class ClrCodeTests
{
    private const ulong Stub = 0x7F3A_5E65_0018;

    [Fact]
    public void An_x64_stub_loads_its_data_relative_to_its_next_instruction()
    {
        // mov r10, [rip+0x3FF9]; jmp [rip+0x3FFA], as a .NET 11 stub precode reads in a dump.
        byte[] code = [0x4C, 0x8B, 0x15, 0xF9, 0x3F, 0x00, 0x00, 0xFF, 0x25, 0xFA, 0x3F, 0x00, 0x00];

        Assert.Equal(Stub + 0x4000, ClrCode.DataSlot(Architecture.X64, Stub, code));
    }

    [Fact]
    public void An_x64_displacement_is_signed()
    {
        byte[] code = [0x4C, 0x8B, 0x15, 0xF9, 0xFF, 0xFF, 0xFF];

        Assert.Equal(Stub, ClrCode.DataSlot(Architecture.X64, Stub, code));
    }

    [Fact]
    public void An_arm64_stub_loads_its_target_then_its_secret_parameter_from_the_slot_before()
    {
        // ldr x10, [pc+0x4008]; ldr x12, [pc+0x3FFC]; br x10, as the runtime's template assembles for 16 KiB pages.
        byte[] code = [0x4A, 0x00, 0x02, 0x58, 0xEC, 0xFF, 0x01, 0x58, 0x40, 0x01, 0x1F, 0xD6];

        Assert.Equal(Stub + 0x4000, ClrCode.DataSlot(Architecture.Arm64, Stub, code));
    }

    [Fact]
    public void An_arm64_literal_offset_is_a_signed_count_of_words()
    {
        // ldr x10, [pc+8]; ldr x12, [pc-4]: the secret parameter at the stub itself, the target one pointer after it.
        byte[] code = [0x4A, 0x00, 0x00, 0x58, 0xEC, 0xFF, 0xFF, 0x58];

        Assert.Equal(Stub, ClrCode.DataSlot(Architecture.Arm64, Stub, code));
    }

    [Theory]
    [InlineData(Architecture.X64, new byte[] { 0x49, 0x8B, 0x15, 0xF9, 0x3F, 0x00, 0x00 })]
    [InlineData(Architecture.X64, new byte[] { 0x4C, 0x8B, 0x15 })]
    [InlineData(Architecture.Arm64, new byte[] { 0x4A, 0x00, 0x02, 0x58 })]
    [InlineData(Architecture.Arm64, new byte[] { 0x4A, 0x00, 0x02, 0x58, 0xEB, 0xFF, 0x01, 0x58 })]
    [InlineData(Architecture.Arm64, new byte[] { 0x4A, 0x00, 0x02, 0x58, 0x0C, 0x00, 0x02, 0x58 })]
    [InlineData(Architecture.Arm64, new byte[] { 0xEC, 0xFF, 0x01, 0x58, 0x4A, 0x00, 0x02, 0x58 })]
    [InlineData(Architecture.X86, new byte[] { 0x4C, 0x8B, 0x15, 0xF9, 0x3F, 0x00, 0x00 })]
    public void Other_code_is_no_stub(Architecture architecture, byte[] code)
    {
        Assert.Null(ClrCode.DataSlot(architecture, Stub, code));
    }

    [Fact]
    public void A_stub_keeps_its_method_desc_as_its_secret_parameter()
    {
        var memory = new FakeMemory(Stub, 0x4100);
        memory.Word(Stub, 0x00003FF9_158B4C);
        memory.Word(Stub + 0x4000, 0x7F3A_5D44_49E8);
        memory.Word(Stub + 0x4010, 0x05);

        Assert.Equal(0x7F3A_5D44_49E8ul, ClrCode.StubMethodDesc(memory, Architecture.X64, Stub));
    }

    [Fact]
    public void A_return_buffer_stub_keeps_its_method_desc_in_its_own_data()
    {
        const ulong ownData = Stub + 0x4080;
        var memory = new FakeMemory(Stub, 0x4100);
        memory.Word(Stub, 0x00003FF9_158B4C);
        memory.Word(Stub + 0x4000, ownData);
        memory.Word(Stub + 0x4010, 0x08);
        memory.Word(ownData, 0x7FE4_FF26_9A40);
        memory.Word(ownData + 8, 0x7FE4_FF39_D888);

        Assert.Equal(0x7FE4_FF39_D888ul, ClrCode.StubMethodDesc(memory, Architecture.X64, Stub));
    }

    [Fact]
    public void An_arm64_stub_keeps_its_method_desc_as_its_secret_parameter()
    {
        var memory = new FakeMemory(Stub, 0x4100);
        memory.Word(Stub, 0x5801FFEC_5802004A);
        memory.Word(Stub + 0x4000, 0x0000_0001_0A3C_1E48);
        memory.Word(Stub + 0x4008, 0x0000_0001_0A3B_0000);
        memory.Word(Stub + 0x4010, 0x05);

        Assert.Equal(0x0000_0001_0A3C_1E48ul, ClrCode.StubMethodDesc(memory, Architecture.Arm64, Stub));
    }

    [Fact]
    public void Without_its_code_a_stub_is_read_from_the_data_one_interleaving_page_after_it()
    {
        var memory = new FakeMemory(Stub + 0x4000, 0x100);
        memory.Word(Stub + 0x4000, 0x7F3A_5D44_49E8);
        memory.Word(Stub + 0x4010, 0x03);

        Assert.Equal(0x7F3A_5D44_49E8ul, ClrCode.StubMethodDesc(memory, Architecture.X64, Stub));
        Assert.Null(ClrCode.StubMethodDesc(memory, Architecture.X86, Stub));
    }

    [Fact]
    public void Code_that_is_no_stub_keeps_no_method_desc()
    {
        var memory = new FakeMemory(Stub, 0x4100);
        memory.Word(Stub, 0x9090_9090_9090_90CC);
        memory.Word(Stub + 0x4000, 0x7F3A_5D44_49E8);

        Assert.Null(ClrCode.StubMethodDesc(memory, Architecture.X64, Stub));
    }
}
