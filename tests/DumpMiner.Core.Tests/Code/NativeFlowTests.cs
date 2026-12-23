// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Native;
using DumpMiner.Tests.TestSupport;
using Iced.Intel;
using static Iced.Intel.AssemblerRegisters;

namespace DumpMiner.Tests.Code;

public sealed class NativeFlowTests
{
    private const ulong Start = 0x7f00_0000_1000;
    private const ulong Callee = 0x7f00_0000_8000;
    private const ulong Stack = 0x7ffc_0000_0000;
    private const ulong Order = 0x7f10_0000_0100;

    private const int Rcx = 1;
    private const int Rsi = 6;
    private const int Rdi = 7;

    [Fact]
    public void A_null_read_from_a_field_leads_to_the_object_that_the_method_was_given()
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.mov(rax, __[rdi + 0x18]);
                a.mov(rcx, __[rax + 0x10]);
            },
            new() { ["rdi"] = Order },
            Memory(Order, 0x20));

        (NativeValue pointer, long displacement) = flow.NearNull()!.Value;

        Assert.Equal((NativeValueKind.Loaded, 0x18L, 0UL, 0x10L), (pointer.Kind, pointer.Displacement, pointer.Now, displacement));
        Assert.Equal((NativeValueKind.Passed, Rdi, Order), (pointer.Base!.Kind, pointer.Base.Register, pointer.Base.Now));
    }

    [Fact]
    public void An_argument_that_only_the_stack_still_holds_is_found_there()
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.mov(__[rbp - 8], rdi);
                a.call(Callee);
                a.mov(rax, __[rbp - 8]);
                a.mov(rax, __[rax + 8]);
                a.mov(rcx, __[rax]);
            },
            new() { ["rbp"] = Stack + 0x40 },
            new RangeMemory(new() { [Order] = new byte[0x20], [Stack + 0x38] = BitConverter.GetBytes(Order) }));

        NativeValue pointer = flow.NearNull()!.Value.Pointer;

        Assert.Equal((NativeValueKind.Loaded, 8L), (pointer.Kind, pointer.Displacement));
        Assert.Equal((NativeValueKind.Passed, Rdi, Order), (pointer.Base!.Kind, pointer.Base.Register, pointer.Base.Now));
        Assert.Equal(Order, flow.Passed[Rdi]);
    }

    [Fact]
    public void What_a_call_returned_names_the_method_it_reached()
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.call(Callee);
                a.mov(rcx, __[rax + 8]);
            });

        NativeValue pointer = flow.NearNull()!.Value.Pointer;

        Assert.Equal((NativeValueKind.Returned, "Shop.Order.Find", 0), (pointer.Kind, pointer.Target?.Method?.Name, pointer.At));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_on_Windows_does_a_call_keep_rsi(bool windows)
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.mov(rsi, __[rbx + 8]);
                a.call(Callee);
                a.mov(rax, __[rsi]);
            },
            windows: windows);

        Assert.Equal(windows ? NativeValueKind.Loaded : NativeValueKind.Unknown, flow.NearNull()!.Value.Pointer.Kind);
    }

    [Theory]
    [InlineData(true, Rcx)]
    [InlineData(false, Rdi)]
    public void A_call_that_failed_in_a_stub_was_given_a_null_object(bool windows, int register)
    {
        NativeFlow flow = Stopped(static a => a.call(Callee), windows: windows);

        (NativeValue pointer, long displacement) = flow.NearNull()!.Value;

        Assert.Equal((NativeValueKind.Passed, register, 0L), (pointer.Kind, pointer.Register, displacement));
    }

    [Fact]
    public void An_address_that_is_not_near_null_made_nothing_fail()
    {
        NativeFlow flow = Stopped(static a => a.mov(rax, __[rdi + 8]), new() { ["rdi"] = Order });

        Assert.Null(flow.NearNull());
    }

    [Fact]
    public void A_value_from_one_of_two_ways_is_a_choice_until_the_registers_rule_one_out()
    {
        NativeFlow flow = Stopped(
            a =>
            {
                Label found = a.CreateLabel();
                a.mov(rax, rsi);
                a.test(rbx, rbx);
                a.jne(found);
                a.mov(rax, __[rdi + 8]);
                a.Label(ref found);
                a.mov(rcx, __[rax]);
            },
            new() { ["rdi"] = Order, ["rsi"] = Order + 0x100 },
            Memory(Order, 0x20));

        NativeValue pointer = flow.NearNull()!.Value.Pointer;

        Assert.Equal(NativeValueKind.Choice, pointer.Kind);
        Assert.Equal([NativeValueKind.Loaded, NativeValueKind.Passed], pointer.Choices.Select(static c => c.Kind).Order());

        // The other way gave what rsi still holds, which is no null.
        Assert.Equal((NativeValueKind.Loaded, 8L), (pointer.WhenMissing().Kind, pointer.WhenMissing().Displacement));
    }

    [Fact]
    public void A_variable_whose_address_a_call_got_may_have_been_written_by_it()
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.mov(__[rsp + 8], rbx);
                a.lea(rdi, __[rsp + 8]);
                a.call(Callee);
                a.mov(rax, __[rsp + 8]);
                a.mov(rcx, __[rax]);
            },
            memory: Memory(Stack, 0x40));

        Assert.Equal((NativeValueKind.Exposed, 2), (flow.NearNull()!.Value.Pointer.Kind, flow.NearNull()!.Value.Pointer.At));
    }

    [Fact]
    public void A_loop_that_walks_a_list_ends_at_the_field_it_walks_by()
    {
        NativeFlow flow = Stopped(
            a =>
            {
                Label next = a.CreateLabel();
                a.mov(rax, rdi);
                a.Label(ref next);
                a.mov(rax, __[rax + 8]);
                a.cmp(__dword_ptr[rax + 0x10], 5);
                a.jne(next);
                a.ret();
            },
            stop: 2);

        NativeValue pointer = flow.NearNull()!.Value.Pointer;

        Assert.Equal((NativeValueKind.Loaded, 8L), (pointer.Kind, pointer.Displacement));
        Assert.Equal(NativeValueKind.Choice, pointer.Base!.Kind);
    }

    [Theory]
    [InlineData(0UL, true)]
    [InlineData(0xffff_ffff_0000_0000UL, true)]
    [InlineData(7UL, false)]
    public void A_division_failed_for_its_divisor_only_when_the_bytes_it_used_are_zero(ulong divisor, bool found)
    {
        NativeFlow flow = Stopped(static a => a.idiv(ecx), new() { ["rcx"] = divisor });

        Assert.Equal(found ? NativeValueKind.Passed : null, flow.ZeroDivisor()?.Kind);
    }

    [Fact]
    public void An_instruction_that_is_no_division_has_no_divisor() => Assert.Null(Stopped(static a => a.mov(rax, __[rcx])).ZeroDivisor());

    [Theory]
    [InlineData(false, 0x18L)]
    [InlineData(true, 0x20L)]
    public void A_throw_on_the_way_of_a_null_was_reached_by_that_null(bool byComparison, long field)
    {
        NativeFlow flow = Stopped(
            a =>
            {
                Label some = a.CreateLabel();
                a.mov(rax, __[rdi + 0x18]);
                a.mov(rbx, __[rdi + 0x20]);
                if (byComparison)
                {
                    a.cmp(rbx, 0);
                }
                else
                {
                    a.test(rax, rax);
                }

                a.jne(some);
                a.call(Callee);
                a.Label(ref some);
                a.ret();
            },
            new() { ["rdi"] = Order },
            stop: 4);

        Assert.Equal([(NativeValueKind.Loaded, field)], flow.FoundZero().Select(static v => (v.Kind, v.Displacement)));
    }

    // The flow of code that stopped at an instruction, the last one unless said otherwise. Registers not given hold 0.
    private static NativeFlow Stopped(Action<Assembler> write, Dictionary<string, ulong>? holding = null, RangeMemory? memory = null, bool windows = false, int? stop = null)
    {
        var assembler = new Assembler(64);
        write(assembler);
        using var bytes = new MemoryStream();
        assembler.Assemble(new StreamCodeWriter(bytes), Start);
        var decoder = Decoder.Create(64, new ByteArrayCodeReader(bytes.ToArray()), Start);
        List<Instruction> instructions = [];
        while (decoder.IP < Start + (ulong)bytes.Length)
        {
            instructions.Add(decoder.Decode());
        }

        string[] names = ["rax", "rcx", "rdx", "rbx", "rsp", "rbp", "rsi", "rdi", "r8", "r9", "r10", "r11", "r12", "r13", "r14", "r15"];
        var registers = new X64Registers();
        for (int i = 0; i < names.Length; i++)
        {
            registers.Set(i, holding?.GetValueOrDefault(names[i]) ?? 0);
        }

        registers.Set(X64Registers.Rsp, Stack);
        var code = new NativeCode(instructions, windows, static i => i.NearBranchTarget == Callee ? Target("Shop.Order.Find") : null);
        return new NativeFlow(code, memory ?? new RangeMemory([]), registers, NativeFlow.AllRegisters, stop ?? instructions.Count - 1);
    }

    private static CallTarget Target(string method) => new()
    {
        Address = null,
        Cell = null,
        Method = new MethodRef { Name = method },
        Helper = null,
        ThroughStub = false,
    };

    private static RangeMemory Memory(ulong start, int length) => new(new() { [start] = new byte[length] });
}
