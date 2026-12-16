// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ReturnAddressesTests
{
    [Theory]
    [InlineData("E8 10 20 30 40", true)] // call rel32
    [InlineData("FF 15 10 20 30 40", true)] // call [rip+disp32]
    [InlineData("FF D0", true)] // call rax
    [InlineData("41 FF D3", true)] // call r11
    [InlineData("FF 50 20", true)] // call [rax+0x20]
    [InlineData("FF 14 24", true)] // call [rsp]
    [InlineData("FF 54 24 08", true)] // call [rsp+8]
    [InlineData("FF 94 24 00 01 00 00", true)] // call [rsp+0x100]
    [InlineData("48 8B 45 F8", false)] // mov rax, [rbp-8]
    [InlineData("48 83 C4 28", false)] // add rsp, 0x28
    [InlineData("FF E0", false)] // jmp rax
    [InlineData("FF 25 10 20 30 40", false)] // jmp [rip+disp32]
    public void On_x64_a_return_address_follows_a_call_instruction(string bytes, bool call) =>
        Assert.Equal(call, ReturnAddresses.FollowsCall(Architecture.X64, Before(bytes, 7)));

    [Theory]
    [InlineData(0x97FFFFF0u, true)] // bl
    [InlineData(0xD63F0200u, true)] // blr x16
    [InlineData(0xD61F0200u, false)] // br x16
    [InlineData(0xD65F03C0u, false)] // ret
    [InlineData(0x91000400u, false)] // add x0, x0, #1
    public void On_Arm64_a_return_address_follows_a_branch_with_link(uint instruction, bool call) =>
        Assert.Equal(call, ReturnAddresses.FollowsCall(Architecture.Arm64, BitConverter.GetBytes(instruction)));

    // The instruction ends where the return address starts; nops fill the bytes before it.
    private static byte[] Before(string hex, int length)
    {
        byte[] instruction = [.. hex.Split(' ').Select(b => byte.Parse(b, NumberStyles.HexNumber, CultureInfo.InvariantCulture))];
        return [.. Enumerable.Repeat((byte)0x90, length - instruction.Length), .. instruction];
    }
}
