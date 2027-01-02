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
    private const ulong Unnamed = 0x7f00_0000_8800;
    private const ulong WriteBarrier = 0x7f00_0000_9000;
    private const ulong CopyBarrier = 0x7f00_0000_a000;
    private const ulong Stack = 0x7ffc_0000_0000;
    private const ulong Order = 0x7f10_0000_0100;

    private const int Rcx = 1;
    private const int Rbx = 3;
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

        (NativeValue pointer, long? displacement) = flow.NearNull()!.Value;

        Assert.Equal((NativeValueKind.Loaded, 0x18L, 0UL, 0x10L), (pointer.Kind, pointer.Displacement, pointer.Now, displacement));
        Assert.Equal((NativeValueKind.Passed, Rdi, Order), (pointer.Base!.Kind, pointer.Base.Register, pointer.Base.Now));
    }

    [Theory]
    [InlineData(nameof(StaleObjects.None), true, true)]
    [InlineData(nameof(StaleObjects.InRegisters), false, true)]
    [InlineData(nameof(StaleObjects.InRegistersAndStack), false, false)]
    public void An_address_from_before_a_garbage_collection_is_not_known(string stale, bool inRegister, bool onStack)
    {
        var memory = new RangeMemory(new() { [Order] = new byte[0x40], [Stack] = [.. new byte[8], .. BitConverter.GetBytes(Order)] });
        NativeFlow ofRegister = Stopped(
            a =>
            {
                a.mov(rax, __[rbx + (rsi * 8) + 0x10]);
                a.mov(rcx, __[rax]);
            },
            new() { ["rbx"] = Order, ["rsi"] = 3 },
            memory,
            stale: Enum.Parse<StaleObjects>(stale));
        NativeFlow ofSlot = Stopped(
            a =>
            {
                a.mov(rax, __[rsp + 8]);
                a.mov(rax, __[rax + 0x18]);
                a.mov(rcx, __[rax]);
            },
            memory: memory,
            stale: Enum.Parse<StaleObjects>(stale));

        NativeValue element = ofRegister.NearNull()!.Value.Pointer;
        NativeValue field = ofSlot.NearNull()!.Value.Pointer;

        Assert.Equal((0UL, inRegister ? Order : null, 3UL), (element.Now, element.Base!.Now, element.Index!.Now));
        Assert.Equal((0UL, onStack ? Order : null), (field.Now, field.Base!.Now));
    }

    [Theory]
    [InlineData("a reference", 8)]
    [InlineData("a length", 4)]
    [InlineData("a length that a method without a result does not use", 0, false)]
    [InlineData("a length, before what the dump lacks", 0)]
    [InlineData("a character", 2)]
    [InlineData("a comparison with a number", 1)]
    [InlineData("a test for null", 0)]
    [InlineData("a value that is replaced", 0)]
    [InlineData("a value that one way uses", 4)]
    [InlineData("a value that no way uses", 0)]
    [InlineData("an argument", 4)]
    [InlineData("a call", 0)]
    [InlineData("an address", 0)]
    public void An_instruction_tells_how_many_bytes_it_uses(string of, int bytes, bool returns = true)
    {
        NativeFlow flow = Stopped(
            a =>
            {
                switch (of)
                {
                    case "a reference":
                        a.mov(rax, __[rdi + 8]);
                        break;
                    case "a length" or "a length that a method without a result does not use":
                        a.mov(eax, __[rdi + 8]);
                        a.ret();
                        break;
                    case "a length, before what the dump lacks":
                        a.mov(eax, __[rdi + 8]);
                        break;
                    case "a character":
                        a.movzx(eax, __word_ptr[rdi + 0xc]);
                        a.ret();
                        break;
                    case "a comparison with a number":
                        a.cmp(__byte_ptr[rdi + 8], 1);
                        break;
                    case "a test for null":
                        a.cmp(__[rdi], edi);
                        break;
                    case "a value that is replaced":
                        a.mov(ebx, __[rdi + 8]);
                        a.mov(rbx, __[rsi]);
                        a.mov(rax, rbx);
                        break;
                    case "a value that one way uses" or "a value that no way uses":
                        Label other = a.CreateLabel();
                        a.mov(ecx, __[rdi + 8]);
                        a.test(esi, esi);
                        a.je(other);
                        a.xor(ecx, ecx);
                        a.ret();
                        a.Label(ref other);
                        a.mov(eax, of == "a value that one way uses" ? ecx : esi);
                        a.ret();
                        break;
                    case "an argument":
                        a.mov(edi, __[rdi + 8]);
                        a.call(Callee);
                        break;
                    case "a call":
                        a.call(__qword_ptr[rax + 0x20]);
                        break;
                    default:
                        a.lea(rax, __[rdi + 8]);
                        break;
                }
            },
            stop: 0);

        Assert.Equal(bytes, flow.AccessSize(returns));
    }

    [Fact]
    public void An_argument_that_only_the_stack_still_holds_is_found_there()
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.lea(rbp, __[rsp + 0x40]);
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

    // Without a frame pointer, the code uses the register like any other: here for a struct on the stack of the caller.
    [Fact]
    public void What_the_frame_pointer_leads_to_is_no_variable_where_the_code_keeps_something_else_in_it()
    {
        const ulong Struct = Stack + 0x200;
        NativeFlow flow = Stopped(
            static a =>
            {
                a.push(rbp);
                a.push(rbx);
                a.sub(rsp, 0x28);
                a.mov(rbp, __[rsp + 0x70]);
                a.mov(rdx, __[rbp + 0x18]);
                a.cmp(__[rdx], dl);
            },
            new() { ["rbp"] = Struct },
            new RangeMemory(new() { [Stack + 0x70] = BitConverter.GetBytes(Struct), [Struct] = new byte[0x20] }),
            windows: true);

        NativeValue pointer = flow.NearNull()!.Value.Pointer;

        Assert.Equal((NativeValueKind.Loaded, 0x18L, 0UL), (pointer.Kind, pointer.Displacement, pointer.Now));
        Assert.Equal((NativeValueKind.Passed, null, Struct), (pointer.Base!.Kind, pointer.Base.Register, pointer.Base.Now));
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

    [Fact]
    public void What_was_read_from_what_a_call_returned_leads_to_what_that_call_was_passed()
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.mov(esi, 101);
                a.call(Callee);
                a.mov(rdi, rax);
                a.mov(esi, 102);
                a.call(Callee);
                a.mov(rax, __[rax + 8]);
                a.mov(rcx, __[rax + 0x10]);
            });

        NativeValue second = Assert.Single(flow.NearNull()!.Value.Pointer.OfCalls);
        NativeValue first = Assert.Single(flow.Register(Rdi, second.At).OfCalls);

        Assert.Equal((4, 102UL), (second.At, flow.Register(Rsi, second.At).Now));
        Assert.Equal((1, 101UL), (first.At, flow.Register(Rsi, first.At).Now));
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

        (NativeValue pointer, long? displacement) = flow.NearNull()!.Value;

        Assert.Equal((NativeValueKind.Passed, register, 0L), (pointer.Kind, pointer.Register, displacement));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_helper_that_was_refused_the_place_of_a_field_was_given_a_null_object(bool windows)
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.mov(windows ? rcx : rdi, __[rbx + 0x10]);
                a.add(windows ? rcx : rdi, 0x18);
                a.call(WriteBarrier);
            },
            new() { [windows ? "rcx" : "rdi"] = 0x18 },
            windows: windows);

        (NativeValue pointer, long? displacement) = flow.NearNull()!.Value;

        Assert.Equal((NativeValueKind.Loaded, 0x10L, 0x18L), (pointer.Kind, pointer.Displacement, displacement));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void How_far_from_null_a_helper_was_to_store_the_register_says_without_the_code(bool windows)
    {
        NativeFlow flow = Stopped(static a => a.call(WriteBarrier), new() { [windows ? "rcx" : "rdi"] = 0x18 }, windows: windows, partial: true);

        Assert.Equal((NativeValueKind.Unknown, 0x18L), (flow.NearNull()!.Value.Pointer.Kind, flow.NearNull()!.Value.Displacement));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_helper_that_copies_was_refused_where_it_reads_or_where_it_stores(bool reads)
    {
        // On Windows it gets nothing in the register of a first argument, which holds what was there before.
        NativeFlow flow = Stopped(
            static a => a.call(CopyBarrier), new() { ["rcx"] = 2, ["rsi"] = reads ? 0x20 : Order, ["rdi"] = reads ? Order : 0x20 }, windows: true);

        (NativeValue pointer, long? displacement) = flow.NearNull()!.Value;

        Assert.Equal((reads ? Rsi : Rdi, 0x20L), (pointer.Register, displacement));
    }

    [Fact]
    public void Each_way_that_led_to_an_address_leads_to_its_object()
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.mov(rax, __[rbx + 0x10]);
                a.lea(rdi, __[rax + 0x18]);
                a.call(WriteBarrier);
            },
            new() { ["rdi"] = 0x18 },
            partial: true);

        (NativeValue pointer, long? displacement) = flow.NearNull()!.Value;

        Assert.Equal(0x18L, displacement);
        Assert.Equal([(NativeValueKind.Unknown, 0L), (NativeValueKind.Loaded, 0x10L)], pointer.Choices.Select(static c => (c.Kind, c.Displacement)).Order());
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

    // The call gets the address of a struct at 8, whose second field is at 16.
    [Theory]
    [InlineData(true, nameof(NativeValueKind.Unknown))]
    [InlineData(false, nameof(NativeValueKind.Constant))]
    public void A_field_that_a_method_cleared_before_its_own_code_ran_is_what_a_call_made_of_it(bool setsUp, string kind)
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.sub(rsp, 0x40);
                a.xor(eax, eax);
                a.mov(__[rsp + 0x10], rax);
                a.lea(rdi, __[rsp + 8]);
                a.call(Callee);
                a.mov(rax, __[rsp + 0x10]);
                a.mov(rcx, __[rax]);
            },
            memory: Memory(Stack, 0x80),
            setsUp: _ => setsUp);

        Assert.Equal(kind, flow.NearNull()!.Value.Pointer.Kind.ToString());
    }

    [Theory]
    [InlineData(0x10, nameof(NativeValueKind.Unknown))]
    [InlineData(0x50, nameof(NativeValueKind.Passed))]
    public void Only_beyond_the_methods_own_part_of_the_stack_is_a_value_what_the_caller_passed(int offset, string kind)
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.push(rbx);
                a.sub(rsp, 0x38);
                a.mov(rax, __[rsp + offset]);
                a.mov(rcx, __[rax]);
            },
            memory: Memory(Stack, 0x80));

        Assert.Equal(kind, flow.NearNull()!.Value.Pointer.Kind.ToString());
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

    [Fact]
    public void A_throw_that_several_tests_lead_to_is_told_with_what_each_of_them_found()
    {
        NativeFlow flow = Stopped(
            a =>
            {
                Label none = a.CreateLabel();
                a.mov(rax, __[rdi + 0x18]);
                a.test(rax, rax);
                a.je(none);
                a.mov(rbx, __[rdi + 0x20]);
                a.test(rbx, rbx);
                a.je(none);
                a.cmp(rbx, rax);
                a.jg(none);
                a.ret();
                a.Label(ref none);
                a.call(Callee);
            },
            new() { ["rdi"] = Order });

        // The third way was not taken for a null.
        Assert.Equal(
            [(NativeValueKind.Unknown, 0L), (NativeValueKind.Loaded, 0x18L), (NativeValueKind.Loaded, 0x20L)],
            flow.Ways().Select(static w => (w.Kind, w.Displacement)).Order());
        Assert.Empty(flow.FoundZero());
    }

    [Theory]
    [InlineData(false, 5L)]
    [InlineData(true, null)] // the code before the throw put that 5 there
    public void A_throw_did_not_come_from_a_test_for_zero_of_a_register_that_still_holds_something(bool written, long? first)
    {
        NativeFlow flow = Stopped(
            a =>
            {
                Label none = a.CreateLabel();
                a.mov(rax, __[rdi + 0x18]);
                a.test(rax, rax);
                a.je(none);
                a.mov(rbx, __[rdi + 0x20]);
                a.test(rbx, rbx);
                a.je(none);
                a.ret();
                a.Label(ref none);
                if (written)
                {
                    a.mov(eax, 5);
                }

                a.call(Callee);
            },
            new() { ["rdi"] = Order, ["rax"] = 5 });

        Assert.Equal([(0x18L, (ulong?)first), (0x20L, 0UL)], flow.Ways().Select(static w => (w.Displacement, w.Now)).Order());
    }

    [Fact]
    public void A_throw_at_the_start_or_in_part_of_the_code_has_no_test_that_led_there()
    {
        Assert.Equal([NativeValueKind.Unknown], Stopped(static a => a.call(Callee)).Ways().Select(static w => w.Kind));
        Assert.Empty(Stopped(static a => a.call(Callee), partial: true).Ways());
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void A_throw_that_one_branch_leads_to_belongs_to_the_operation_with_that_branch(int branches, bool isKnown)
    {
        void Write(Assembler a)
        {
            Label none = a.CreateLabel();
            for (int i = 0; i < branches; i++)
            {
                a.cmp(__byte_ptr[rdi + 0x18 + i], 0);
                a.je(none);
            }

            a.ret();
            a.Label(ref none);
            a.mov(edi, 7);
            a.call(Callee);
        }

        Assert.Equal(isKnown ? Start + 4 : null, Stopped(Write, new() { ["rdi"] = Order }).OnlyBranch);
        Assert.Null(Stopped(Write, new() { ["rdi"] = Order }, partial: true).OnlyBranch);
        Assert.Null(Stopped(static a => a.call(Callee)).OnlyBranch);
    }

    [Theory]
    [InlineData("a stub's cell", true)]
    [InlineData("a table of the object", true)]
    [InlineData("a table, loaded before", true)]
    [InlineData("a fixed place", false)]
    [InlineData("a number", false)]
    public void What_a_call_reaches_was_looked_up_when_the_code_got_it_from_an_object_or_a_cell(string by, bool looksUp)
    {
        NativeFlow flow = Stopped(a =>
        {
            switch (by)
            {
                case "a stub's cell":
                    a.mov(r11, 0x7f00_0000_c000);
                    a.call(__qword_ptr[r11]);
                    break;
                case "a table of the object":
                    a.mov(rax, __[rdi]);
                    a.call(__qword_ptr[rax + 0x40]);
                    break;
                case "a table, loaded before":
                    a.mov(rax, __[rdi]);
                    a.mov(rax, __[rax + 0x40]);
                    a.call(rax);
                    break;
                case "a fixed place":
                    a.call(__qword_ptr[0x7f00_0000]);
                    break;
                default:
                    a.mov(rax, 0x7f00_0000_d000);
                    a.call(rax);
                    break;
            }

            a.mov(rcx, __[rax + 8]);
        });

        NativeValue pointer = flow.NearNull()!.Value.Pointer;

        Assert.Equal((NativeValueKind.Returned, null, looksUp), (pointer.Kind, pointer.Target, pointer.LooksUp));
    }

    [Theory]
    [InlineData("nothing", true)]
    [InlineData("an index", false)]
    [InlineData("an index set there", true)]
    [InlineData("the continuation", true)]
    public void A_call_returns_nothing_when_the_code_behind_it_reads_a_register_that_no_call_keeps(string read, bool returns)
    {
        NativeFlow flow = Stopped(a =>
        {
            a.call(Callee);
            switch (read)
            {
                case "an index":
                    a.mov(edx, ecx);
                    break;
                case "an index set there":
                    a.mov(ecx, 1);
                    a.mov(edx, ecx);
                    break;
                case "the continuation":
                    a.mov(rdx, rcx);
                    break;
            }

            a.mov(rcx, __[rax + 8]);
        });

        Assert.Equal(returns ? NativeValueKind.Returned : NativeValueKind.Unknown, flow.NearNull()!.Value.Pointer.Kind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_store_through_a_pointer_can_reach_an_exposed_variable_unless_the_caller_passed_the_pointer(bool passed)
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.mov(__[rsp + 8], rbx);
                a.lea(rcx, __[rsp + 8]);
                if (!passed)
                {
                    a.call(Callee);
                    a.mov(rsi, rax);
                    a.mov(__[rsp + 8], rbx);
                }

                a.mov(__qword_ptr[rsi + 0x10], rdx);
                a.mov(rax, __[rsp + 8]);
                a.mov(rcx, __[rax]);
            },
            memory: Memory(Stack, 0x40));

        NativeValue pointer = flow.NearNull()!.Value.Pointer;

        Assert.Equal(passed ? (NativeValueKind.Passed, 3) : (NativeValueKind.Unknown, null), (pointer.Kind, pointer.Register));
    }

    [Fact]
    public void What_is_loaded_from_an_address_that_the_stack_kept_is_loaded_from_there()
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.mov(__[rsp + 0x18], rdi);
                a.lea(rcx, __[rsp + 0x10]);
                a.mov(rax, __[rcx + 8]);
                a.mov(rcx, __[rax]);
            },
            new() { ["rdi"] = 0 },
            Memory(Stack, 0x40));

        Assert.Equal((NativeValueKind.Passed, Rdi), (flow.NearNull()!.Value.Pointer.Kind, flow.NearNull()!.Value.Pointer.Register));
    }

    [Fact]
    public void Of_part_of_the_code_a_value_can_have_come_from_elsewhere_too()
    {
        NativeValue pointer = Stopped(static a => Part(a), new() { ["rdi"] = Order }, Memory(Order, 0x20), partial: true).NearNull()!.Value.Pointer;

        Assert.Equal([NativeValueKind.Unknown, NativeValueKind.Loaded], pointer.Choices.Select(static c => c.Kind).Order());

        // What the compiler does not optimize it loads right before it uses it.
        Assert.Equal(NativeValueKind.Loaded, Stopped(static a => Part(a), new() { ["rdi"] = Order }, Memory(Order, 0x20), partial: true, ownRegisters: true).NearNull()!.Value.Pointer.Kind);

        static void Part(Assembler a)
        {
            a.mov(rax, __[rdi + 0x18]);
            a.mov(rcx, __[rax + 0x10]);
        }
    }

    // What a statement uses can be a text on one way and a field on the other, and the dump can lack the other way.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Code_that_puts_another_number_in_a_register_than_it_has_is_not_the_way_that_was_taken(bool isTaken)
    {
        ulong value = isTaken ? Order : 0;
        NativeValue pointer = Stopped(
            static a =>
            {
                a.mov(rax, Order);
                a.mov(__qword_ptr[rsp + 8], rax);
                a.mov(rdi, __qword_ptr[rsp + 8]);
                a.cmp(__dword_ptr[rdi], edi);
            },
            new() { ["rax"] = value, ["rdi"] = value },
            new RangeMemory(new() { [Stack] = [.. new byte[8], .. BitConverter.GetBytes(value)] }),
            partial: true, ownRegisters: true).Register(Rdi, 3);

        Assert.Equal(isTaken ? [NativeValueKind.Unknown, NativeValueKind.Constant] : [], pointer.Choices.Select(static c => c.Kind).Order());
        Assert.Equal((isTaken ? NativeValueKind.Choice : NativeValueKind.Unknown, value), (pointer.Kind, pointer.Now));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Of_part_of_the_code_a_way_that_is_shown_does_not_tell_what_the_value_is_now(bool partial)
    {
        NativeValue passed = Stopped(
            a =>
            {
                a.mov(rdi, rbx);
                a.mov(esi, 1);
                a.call(Callee);
                a.mov(rcx, __[rax]);
            },
            new() { ["rbx"] = Order },
            partial: partial).Register(Rdi, 2);

        Assert.Equal((partial ? null : Order, Order), (passed.Now, passed.OnShownWays));
    }

    [Theory]
    [InlineData(Callee, false)]
    [InlineData(Unnamed, true)]
    public void What_a_way_through_a_call_that_may_never_return_brought_comes_last(ulong called, bool isUnsure)
    {
        NativeFlow flow = Stopped(
            a =>
            {
                Label throws = a.CreateLabel();
                Label found = a.CreateLabel();
                a.test(rsi, rsi);
                a.je(throws);
                a.mov(rbx, __[rdi + 8]);
                a.jmp(found);
                a.Label(ref throws);
                a.mov(rbx, __[rdi + 0x10]);
                a.call(called);
                a.Label(ref found);
                a.mov(rcx, __[rbx]);
            },
            new() { ["rdi"] = Order },
            Memory(Order, 0x20));

        NativeValue[] choices = [.. flow.NearNull()!.Value.Pointer.Choices];

        Assert.Equal(isUnsure ? [(8L, false), (0x10L, true)] : [(8L, false), (0x10L, false)], choices.Select(static c => (c.Displacement, c.IsUnsure)).Order());
        Assert.Equal(isUnsure, choices[^1] is { Displacement: 0x10, IsUnsure: true });
    }

    [Fact]
    public void A_call_returns_when_no_other_way_leads_behind_it()
    {
        NativeFlow flow = Stopped(
            a =>
            {
                a.mov(rbx, __[rdi + 8]);
                a.call(Unnamed);
                a.mov(rcx, __[rbx]);
            },
            new() { ["rdi"] = Order },
            Memory(Order, 0x20));

        Assert.Equal((8L, false), (flow.NearNull()!.Value.Pointer.Displacement, flow.NearNull()!.Value.Pointer.IsUnsure));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_at_the_methods_own_start_is_a_register_what_the_caller_passed(bool hasStart)
    {
        NativeValue pointer = Stopped(static a => a.mov(rcx, __[rdi + 8]), partial: true, hasStart: hasStart).NearNull()!.Value.Pointer;

        Assert.Equal(hasStart, pointer.Choices.Any(static c => c is { Kind: NativeValueKind.Passed, Register: Rdi }));
    }

    [Fact]
    public void Code_that_took_over_from_other_code_finds_the_variables_where_that_left_them()
    {
        NativeFlow flow = Stopped(a => { a.mov(rbx, __[rsp + 0x40]); a.mov(rcx, __[rbx]); }, new() { ["rsp"] = Stack }, mayPointTo: static _ => false);

        NativeValue pointer = flow.NearNull()!.Value.Pointer;

        Assert.Equal((NativeValueKind.Passed, null, Stack + 0x40), (pointer.Kind, pointer.Register, pointer.Home));
        Assert.Equal([(0, Rbx, Stack + 0x40)], flow.StackLoads);
    }

    [Theory]
    [InlineData(false, nameof(NativeValueKind.Passed))]
    [InlineData(true, nameof(NativeValueKind.Unknown))]
    public void Code_that_took_over_from_other_code_gets_nothing_in_registers(bool tookOver, string expected)
    {
        NativeFlow flow = Stopped(static a => a.mov(rcx, __[rdi]), mayPointTo: tookOver ? static _ => false : null);

        Assert.Equal(expected, flow.NearNull()!.Value.Pointer.Kind.ToString());
    }

    [Theory]
    [InlineData(false, nameof(NativeValueKind.Constant))]
    [InlineData(true, nameof(NativeValueKind.Exposed))]
    public void A_call_can_write_a_variable_that_the_other_code_took_the_address_of(bool isPointedTo, string expected)
    {
        NativeFlow flow = Stopped(
            static a =>
            {
                a.mov(__qword_ptr[rsp + 0x40], 0);
                a.call(Callee);
                a.mov(rbx, __[rsp + 0x40]);
                a.mov(rcx, __[rbx]);
            },
            mayPointTo: place => isPointedTo && place == Stack + 0x40);

        Assert.Equal(expected, flow.NearNull()!.Value.Pointer.Kind.ToString());
    }

    [Fact]
    public void Of_part_of_the_code_no_test_shows_what_was_found_to_be_null()
    {
        NativeFlow flow = Stopped(
            a =>
            {
                Label some = a.CreateLabel();
                a.test(rax, rax);
                a.jne(some);
                a.call(Callee);
                a.Label(ref some);
                a.ret();
            },
            stop: 2,
            partial: true);

        Assert.Empty(flow.FoundZero());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_distance_that_the_code_loaded_counts_and_is_not_taken_for_the_object(bool objectFirst)
    {
        // Code compiled ahead of time reads from the runtime how far a field of another version's class is.
        NativeFlow flow = Stopped(a => a.mov(rcx, objectFirst ? __[rsi + rdi + 8] : __[rdi + rsi + 8]), new() { ["rdi"] = 0x28 });

        (NativeValue pointer, long? displacement) = flow.NearNull()!.Value;

        Assert.Equal((Rsi, 0x30L), (pointer.Register, displacement));
    }

    [Fact]
    public void A_pointer_that_the_code_moved_on_from_null_is_as_far_as_the_register_says()
    {
        NativeFlow flow = Stopped(static a => a.mov(rcx, __[rax + 8]), new() { ["rax"] = 0x10 }, partial: true);

        Assert.Equal(0x18L, flow.NearNull()!.Value.Displacement);
    }

    [Fact]
    public void A_check_for_null_belongs_to_the_call_after_it()
    {
        Assert.Equal(("Shop.Order.Find", false), Prepared(static a =>
        {
            a.cmp(__dword_ptr[rdi], edi);
            a.mov(rsi, rbx);
            a.call(Callee);
        }));
        Assert.Equal(("Shop.Order.Find", true), Prepared(static a =>
        {
            a.mov(rdi, __[rax + 8]);
            a.cmp(__dword_ptr[rdi], edi);
            a.call(Callee);
        }));

        // The call gets another object, or is not the next thing to run.
        Assert.Null(Prepared(static a =>
        {
            a.cmp(__dword_ptr[rdi], edi);
            a.mov(rdi, rbx);
            a.call(Callee);
        }));
        Assert.Null(Prepared(static a =>
        {
            Label other = a.CreateLabel();
            a.cmp(__dword_ptr[rdi], edi);
            a.Label(ref other);
            a.call(Callee);
            a.jmp(other);
        }));
        Assert.Null(Prepared(static a =>
        {
            a.cmp(__dword_ptr[rdi], esi);
            a.call(Callee);
        }));

        static (string?, bool)? Prepared(Action<Assembler> write) => Stopped(write, stop: 0).Prepared() is var (target, loaded) ? (target.Method?.Name, loaded) : null;
    }

    [Fact]
    public void A_check_of_an_objects_type_tells_the_type()
    {
        const ulong MethodTable = 0x7f20_0000_0200;
        Assert.Equal(MethodTable, Stopped(static a => a.cmp(__qword_ptr[rbx], rsi), new() { ["rsi"] = MethodTable }).ComparedWith());
        Assert.Null(Stopped(static a => a.cmp(__qword_ptr[rbx + 8], rsi), new() { ["rsi"] = MethodTable }).ComparedWith());
        Assert.Null(Stopped(static a => a.cmp(__dword_ptr[rbx], esi), new() { ["rsi"] = MethodTable }).ComparedWith());
    }

    // The flow of code that stopped at an instruction, the last one unless said otherwise. Registers not given hold 0.
    private static NativeFlow Stopped(Action<Assembler> write, Dictionary<string, ulong>? holding = null, RangeMemory? memory = null, bool windows = false, int? stop = null,
        bool partial = false, bool hasStart = false, bool ownRegisters = false, StaleObjects stale = StaleObjects.None, Func<ulong, bool>? setsUp = null, Func<ulong, bool>? mayPointTo = null)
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
        var code = new NativeCode(instructions, windows, Target, isWhole: !partial, hasStart);
        return new NativeFlow(code, memory ?? new RangeMemory([]), registers, NativeFlow.AllRegisters, stop ?? instructions.Count - 1, ownRegisters: !partial || ownRegisters, stale, setsUp, mayPointTo);
    }

    private static CallTarget? Target(Instruction instruction) => instruction.NearBranchTarget switch
    {
        Callee => Target("Shop.Order.Find", null),
        WriteBarrier => Target(null, "JIT_WriteBarrier"),
        CopyBarrier => Target(null, "JIT_ByRefWriteBarrier"),
        _ => null,
    };

    private static CallTarget Target(string? method, string? helper) => new()
    {
        Address = null,
        Cell = null,
        Method = method is null ? null : new MethodRef { Name = method },
        Helper = helper,
        ThroughStub = false,
    };

    private static RangeMemory Memory(ulong start, int length) => new(new() { [start] = new byte[length] });
}
