// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Native;
using DumpMiner.Tests.TestSupport;
using Iced.Intel;
using static Iced.Intel.AssemblerRegisters;

namespace DumpMiner.Tests.Analysis;

public sealed class RefusedInstructionTests
{
    // What a heap dump that .NET 8 writes on Windows holds of the code before where a method stopped.
    private const int Held = 15;

    private const ulong Code = 0x7ffe_4d41_0000, Stack = 0x55_d1af_f500;

    // What a call by an interface has: where the call reads the address of the stub, the stub, and the type that it is for.
    private const ulong Cell = 0x7ffe_4d50_0018, Stub = 0x7ffe_4d51_0040, Other = 0x7ffe_4d51_0080, Log = 0x7ffe_4d60_1230, Object = 0x7f10_0000_4560;

    // Each process has the helper at another distance, whose bytes can look like instructions.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_helper_that_was_refused_is_told_wherever_it_is(bool known)
    {
        var random = new Random(8);
        for (int i = 0; i < 20_000; i++)
        {
            ulong helper = Code + (ulong)random.NextInt64(int.MinValue, int.MaxValue);
            (byte[] code, ulong returns) = Assembled(a =>
            {
                a.mov(rcx, __qword_ptr[rbp + 0x10]);
                a.add(rcx, 8);
                a.mov(rdx, __qword_ptr[rbp + 0x18]);
                a.call(helper);
            }, a => a.nop());

            // The register has the address of a field of null.
            bool? own = IsOwn(code, returns, Registers(rcx: 8), known ? helper : null);

            Assert.True(own == false, $"With the helper at {helper:x}, the method's own instruction is told as refused: {own?.ToString() ?? "unknown"}.");
        }
    }

    // Both can have been refused by what the registers have: the next instruction reads through one that is null, too.
    [Theory]
    [InlineData(8, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(16, true)]
    public void A_jump_around_the_call_of_a_helper_is_told_by_what_the_helper_would_have_got(ulong first, bool expected)
    {
        ulong helper = Code + 0x4000;
        (byte[] code, ulong returns) = Assembled(a =>
        {
            a.lea(rcx, __qword_ptr[rdi + 8]);
            a.mov(rdx, rax);
            a.call(helper);
        }, a => a.mov(rcx, __qword_ptr[rdi + 8]));

        Assert.Equal(expected, IsOwn(code, returns, Registers(first), helper));
    }

    // The dump has too little of the code before the call, but no helper writes where an object starts.
    [Theory]
    [InlineData(0, true)]
    [InlineData(8, null)]
    public void What_a_helper_got_is_not_told_where_the_code_that_gave_it_is_missing(ulong first, bool? expected)
    {
        ulong helper = Code + 0x4000;
        (byte[] code, ulong returns) = Assembled(a =>
        {
            a.lea(rcx, __qword_ptr[rdi + 8]);
            a.mov(rdx, __qword_ptr[rsi + 0x1000]);
            a.mov(rdx, __qword_ptr[rdx + 0x1000]);
            a.call(helper);
        }, a => a.mov(rcx, __qword_ptr[rdi + 8]));

        Assert.Equal(expected, IsOwn(code, returns, Registers(first), helper));
    }

    [Fact]
    public void An_instruction_of_the_method_that_was_refused_is_told()
    {
        (byte[] code, ulong refused) = Assembled(a =>
        {
            a.mov(rax, __qword_ptr[rbp + 0x10]);
            a.mov(rax, __qword_ptr[rax + 8]);
            a.mov(__qword_ptr[rbp - 0x10], rax);
            a.mov(rcx, __qword_ptr[rbp - 0x10]);
        }, a => a.mov(rcx, __qword_ptr[rcx + 0x20]));

        Assert.True(IsOwn(code, refused, Registers(rcx: 0), helper: null));
    }

    // Before the first instruction comes the code of another method.
    [Fact]
    public void The_first_instruction_of_a_method_was_refused_itself()
    {
        (byte[] code, ulong start) = Assembled(a => a.call(Code + 0x1000), a => a.mov(rax, __qword_ptr[rcx + 8]));

        Assert.True(IsOwn(code, start, Registers(rcx: 0), helper: Code + 0x1000, start));
    }

    // Damaged memory gave the address, so the dump has nothing there, and the last five bytes before are a call's, too.
    [Fact]
    public void What_the_code_leaves_open_is_not_told()
    {
        (byte[] code, ulong refused) = Assembled(a => a.mov(__dword_ptr[rbp - 0x18], 0x10), a => a.mov(rax, __qword_ptr[rdx + 8]));

        Assert.Null(IsOwn(code, refused, Registers(rcx: 0), helper: null));
        Assert.True(IsOwn(code, refused, Registers(rcx: 0), helper: null, start: Code));
    }

    // Outside of Windows, the runtime marks the registers also when the stub that finds the method of an interface was refused. The
    // next instruction of the method reads through null as well.
    [Theory]
    [InlineData(0, Log, Cell, false)]
    [InlineData(0, 0, Cell, null)]
    [InlineData(0, Log, Cell + 8, true)]
    [InlineData(Object, Log, Cell, true)]
    public void A_stub_that_was_refused_is_told_by_its_registers(ulong by, ulong type, ulong cell, bool? expected)
    {
        Assert.Equal(expected, IsOwnWhenMarked(by, type, cell, a => a.mov(rax, __qword_ptr[rbx + 8])));
    }

    // The next instruction reads through what no call leaves as it was, or through nothing.
    [Fact]
    public void An_instruction_that_needs_a_value_of_its_own_is_told_from_the_stub_before_it()
    {
        Assert.True(IsOwnWhenMarked(by: 0, type: 0, Cell, a => a.mov(rax, __qword_ptr[rdi + 8])));
        Assert.False(IsOwnWhenMarked(by: 0, type: 0, Cell, a => a.cmp(ebx, 2)));
    }

    // A stub for objects of many types keeps no type to compare with.
    [Fact]
    public void A_stub_for_many_types_is_not_told_from_the_next_instruction()
    {
        (byte[] stub, _) = Assembled(a =>
        {
            a.push(rdx);
            a.mov(rax, __qword_ptr[rdi]);
        }, a => a.nop());

        Assert.Null(IsOwnWhenMarked(by: 0, type: 0, Cell, a => a.mov(rax, __qword_ptr[rbx + 8]), stub));
    }

    private static bool? IsOwnWhenMarked(ulong by, ulong type, ulong cell, Action<Assembler> next, byte[]? stub = null)
    {
        (byte[] code, ulong returns) = Assembled(a =>
        {
            a.mov(r11, Cell);
            a.call(__qword_ptr[r11]);
        }, next);
        stub ??= Assembled(a =>
        {
            a.mov(rax, Log);
            a.cmp(__qword_ptr[rdi], rax);
        }, a => a.nop()).Code;
        (byte[] other, _) = Assembled(a => a.mov(rax, __qword_ptr[rsp + 8]), a => a.ret());
        var memory = new RangeMemory(new() { [Code] = code, [Cell] = [.. BitConverter.GetBytes(Stub), .. BitConverter.GetBytes(Other)], [Stub] = stub, [Other] = other }, OSPlatform.Linux);
        X64Registers registers = X64Registers.From(new() { Rdi = by, Rax = type, R11 = cell, Rbx = 0, Rbp = Stack, Rsp = Stack - 0x40 });
        return RefusedInstruction.IsOwn(memory, returns, Code, registers, static _ => null, marked: true);
    }

    private static (byte[] Code, ulong Next) Assembled(Action<Assembler> before, Action<Assembler> next)
    {
        var assembler = new Assembler(64);
        before(assembler);
        Label here = assembler.CreateLabel();
        assembler.Label(ref here);
        next(assembler);
        var stream = new MemoryStream();
        AssemblerResult result = assembler.Assemble(new StreamCodeWriter(stream), Code, BlockEncoderOptions.ReturnNewInstructionOffsets);
        return (stream.ToArray(), result.GetLabelRIP(here));
    }

    private static X64Registers Registers(ulong rcx) => X64Registers.From(new() { Rcx = rcx, Rdx = 0x1234_5678_9ab0, Rbp = Stack, Rsp = Stack - 0x40 });

    private static bool? IsOwn(byte[] code, ulong address, X64Registers registers, ulong? helper, ulong start = 0)
    {
        int at = (int)(address - Code), from = Math.Max(0, at - Held);
        var memory = new RangeMemory(new() { [Code + (ulong)from] = code[from..], [Stack - 0x100] = new byte[0x200] }, OSPlatform.Windows);
        return RefusedInstruction.IsOwn(memory, address, start, registers, i => i.NearBranchTarget == helper
            ? new CallTarget { Address = null, Cell = null, Method = null, Helper = "JIT_WriteBarrier", ThroughStub = false }
            : null);
    }
}
