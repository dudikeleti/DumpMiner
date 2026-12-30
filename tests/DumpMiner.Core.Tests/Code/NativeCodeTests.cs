// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Tests.TestSupport;
using Iced.Intel;
using static Iced.Intel.AssemblerRegisters;

namespace DumpMiner.Tests.Code;

public sealed class NativeCodeTests
{
    private const ulong Start = 0x7f00_0000_1000;

    // What a heap dump that Windows wrote can hold of a frame's code, to each side of where it stopped.
    private const int Held = 15;

    // How a CONTEXT record numbers the registers.
    private const int Rax = 0;
    private const int Rsi = 6;
    private const int Rdi = 7;

    private static readonly CallTarget s_target = new() { Address = null, Cell = null, Method = new MethodRef { Name = "Shop.Order.Find" }, Helper = null, ThroughStub = false };

    [Fact]
    public void Of_part_of_the_code_no_instruction_starts_where_the_code_has_none()
    {
        (byte[] code, List<ulong> starts) = Assembled();
        int found = 0;
        foreach (ulong stop in starts)
        {
            IReadOnlyList<Instruction> part = Part(code, stop);

            Assert.Contains(part, i => i.IP == stop);
            Assert.All(part, i => Assert.Contains(i.IP, starts));
            found += part.Count(i => i.IP < stop);
        }

        // Most of the instructions before where it stopped are found, or the rest of this proves nothing.
        Assert.True(found > starts.Count, $"{found} instructions before {starts.Count} stops.");
    }

    [Fact]
    public void An_instruction_that_the_runtime_maps_is_a_certain_start()
    {
        (byte[] code, List<ulong> starts) = Assembled();
        ulong stop = starts[12];
        ulong mapped = starts.First(s => s >= stop - Held);

        Assert.Equal(mapped, Part(code, stop, starts: [mapped])[0].IP);
    }

    [Fact]
    public void The_methods_own_start_is_a_certain_start()
    {
        (byte[] code, List<ulong> starts) = Assembled();

        Assert.Equal(starts.Take(3), Part(code, starts[2]).Select(static i => i.IP).Take(3));
    }

    [Fact]
    public void Where_a_call_returns_to_the_part_has_the_call()
    {
        (byte[] code, List<ulong> starts) = Assembled(static a =>
        {
            a.mov(rbx, rdi);
            a.mov(rax, __[rbx + 0x18]);
            a.mov(rdi, __[rax + 0x20]);
            a.mov(rsi, rbx);
            a.call(Start + 0x4000);
            a.mov(rcx, rax);
            a.nop();
        });
        ulong returns = starts[5];

        IReadOnlyList<Instruction> part = Part(code, returns, returns: true);

        Assert.Contains(part, i => i.NextIP == returns && i.FlowControl == FlowControl.Call);
        Assert.All(part, i => Assert.Contains(i.IP, starts));
    }

    [Fact]
    public void Of_the_end_of_a_long_number_nothing_is_said()
    {
        // The bytes begin within the address that an instruction loads: read from there, they are other instructions.
        (byte[] code, List<ulong> starts) = Assembled(static a =>
        {
            a.push(rbp);
            a.mov(rdi, 0x0000_7f8b_4808_8b48UL);
            a.mov(rsi, 0x0000_7f8b_4808_8b48UL);
            a.mov(rax, __[rbx]);
            a.ret();
        });

        Assert.All(Part(code, starts[3]), i => Assert.Contains(i.IP, starts));
    }

    [Fact]
    public void Without_the_byte_where_it_stopped_there_is_no_part()
    {
        (byte[] code, List<ulong> starts) = Assembled();

        Assert.Empty(NativeCode.Part(new RangeMemory([]), Start, Start + (ulong)code.Length, starts[4], returns: false, starts: [], static _ => null));
    }

    [Fact]
    public void A_call_that_reaches_a_method_is_a_certain_start()
    {
        // The end of the address that the instruction before the call loads also starts a comparison, which hides the call.
        const int Distance = 0x0089_4810;
        (byte[] code, List<ulong> starts) = Assembled(static a =>
        {
            a.push(rbx);
            a.mov(rsi, 0x0000_7f81_ba29_2bc7UL);
            a.db([0xff, 0x15, .. BitConverter.GetBytes(Distance)]);
            a.mov(rsi, __[rax + 8]);
            a.ret();
        });
        ulong stop = starts[3];

        Assert.Equal(stop, Part(code, stop)[0].IP);
        Assert.Equal(starts[2], Part(code, stop, targets: i => i.IPRelativeMemoryAddress == stop + Distance ? s_target : null)[0].IP);
    }

    [Fact]
    public void A_relative_call_among_other_bytes_is_no_start()
    {
        // The part begins in the first instruction, whose last five bytes read as a call into the same code.
        (byte[] code, List<ulong> starts) = Assembled(static a =>
        {
            a.mov(__dword_ptr[rbp - 0x18], -1);
            a.lea(rdi, __[rbp - 0x20]);
            a.db([0xff, 0x15, 0xff, 0xff, 0x00, 0x00]);
            a.mov(rsi, __[rax + 8]);
            a.ret();
        });

        Assert.Contains(Part(code, starts[3], targets: static _ => s_target)[0].IP, starts);
    }

    [Fact]
    public void A_call_that_can_suspend_its_method_returns_in_rcx_what_the_method_goes_on_from()
    {
        // A call of a runtime async method, a call whose method looks at rcx after another write, and one at the end of the known code.
        (byte[] code, _) = Assembled(static a =>
        {
            Label suspends = a.CreateLabel();
            a.call(Start + 0x4000);
            a.mov(rbx, rax);
            a.test(rcx, rcx);
            a.jne(suspends);
            a.call(Start + 0x5000);
            a.mov(ecx, __dword_ptr[rax + 8]);
            a.mov(rax, __[rbx + (rcx * 8)]);
            a.Label(ref suspends);
            a.call(Start + 0x6000);
        });
        List<Instruction> instructions = [];
        var decoder = Decoder.Create(64, new ByteArrayCodeReader(code), Start);
        while (decoder.IP < Start + (ulong)code.Length)
        {
            instructions.Add(decoder.Decode());
        }

        var native = new NativeCode(instructions, windows: false, static _ => null);

        Assert.Equal([0], Enumerable.Range(0, instructions.Count).Where(native.CanSuspend));
    }

    // A call counts only for the register that it returns a value in: code that uses another one after it knows that the call kept that.
    [Fact]
    public void A_register_gets_its_value_from_the_last_instructions_that_write_it()
    {
        NativeCode code = Whole(static a =>
        {
            Label other = a.CreateLabel();
            Label join = a.CreateLabel();
            a.mov(rdi, __[rsi + 8]);
            a.test(edx, edx);
            a.je(other);
            a.mov(rdi, __[rsi + 0x10]);
            a.jmp(join);
            a.Label(ref other);
            a.mov(rdi, __[rdi + 0x18]);
            a.Label(ref join);
            a.call(Start + 0x4000);
            a.cmp(__dword_ptr[rdi], edi);
        });

        Assert.Equal([3, 5], code.Setters(Rdi, 7).Order());
        Assert.Equal([0], code.Setters(Rdi, 5));
        Assert.Equal([6], code.Setters(Rax, 7));
        Assert.Empty(code.Setters(Rsi, 7));
    }

    [Fact]
    public void The_step_to_the_next_item_of_a_list_is_made_from_the_last_one()
    {
        NativeCode code = Whole(static a =>
        {
            Label next = a.CreateLabel();
            a.mov(rax, __[rbp - 8]);
            a.Label(ref next);
            a.mov(rdi, __[rax + 8]);
            a.mov(rdi, __[rdi + 0x18]);
            a.mov(rsi, __[rsi + 8]);
            a.dec(edx);
            a.jne(next);
            a.ret();
        });

        Assert.True(code.StepsOn(3, Rsi));
        Assert.False(code.StepsOn(2, Rdi));
        Assert.False(code.StepsOn(1, Rdi));
    }

    [Fact]
    public void Code_that_starts_in_another_frame_took_over_from_other_code()
    {
        NativeCode framed = Whole(static a =>
        {
            a.mov(rax, __[rbp]);
            a.push(rax);
            a.sub(rsp, 0x40);
            a.mov(__[rsp + 0x118], rbx);
            a.lea(rbp, __[rsp + 0x40]);
            a.mov(rbx, __[rbp + 0xd0]);
            a.ret();
        });
        NativeCode frameless = Whole(static a =>
        {
            a.sub(rsp, 0x28);
            a.mov(__[rsp + 0x78], rbx);
            a.mov(rbx, __[rsp + 0x60]);
            a.ret();
        });

        Assert.True(framed.TakesOver(1));
        Assert.True(frameless.TakesOver(1));
    }

    // On Windows it can do without a register that it has to keep. Then the place of the variable shows whose frame that is in.
    [Fact]
    public void Code_that_reads_the_stack_past_its_arguments_took_over_from_other_code()
    {
        NativeCode code = Whole(static a =>
        {
            Label next = a.CreateLabel();
            a.sub(rsp, 0x28);
            a.mov(rax, __[rsp + 0x58]);
            a.test(eax, eax);
            a.je(next);
            a.mov(ecx, __dword_ptr[rax + 8]);
            a.Label(ref next);
            a.call(Start + 0x4000);
            a.int3();
        });

        NativeCode onWindows = new(code.Instructions, windows: true, static _ => null, hasStart: true);

        // The address that it returns to is at 0x28, the places of the first four arguments start at 0x30, and the fifth is at 0x50.
        Assert.True(onWindows.TakesOver(1));
        Assert.True(onWindows.TakesOver(5));
        Assert.False(onWindows.TakesOver(6));
        Assert.False(onWindows.TakesOver(null));
        Assert.False(code.TakesOver(1));
    }

    [Fact]
    public void Code_that_checks_for_room_on_the_stack_does_not_show_how_much_it_takes()
    {
        NativeCode code = Whole(static a =>
        {
            a.lea(rax, __[rsp - 0x3028]);
            a.call(Start + 0x4000);
            a.mov(rsp, rax);
            a.mov(rax, __[rsp + 0x3020]);
            a.ret();
        });

        Assert.False(new NativeCode(code.Instructions, windows: true, static _ => null, hasStart: true).TakesOver(1));
    }

    [Fact]
    public void The_register_for_the_frame_pointer_holds_one_only_where_the_code_puts_it_there()
    {
        NativeCode framed = Whole(static a =>
        {
            a.push(rbp);
            a.sub(rsp, 0x10);
            a.lea(rbp, __[rsp + 0x10]);
            a.mov(rax, __[rbp - 8]);
            a.ret();
        });
        NativeCode other = Whole(static a =>
        {
            a.push(rbp);
            a.mov(rbp, rcx);
            a.mov(rax, __[rbp + 8]);
            a.pop(rbp);
            a.ret();
        });
        NativeCode handler = Whole(static a =>
        {
            a.push(rbp);
            a.mov(rbp, __[rcx + 0x30]);
            a.mov(__[rsp + 0x30], rbp);
            a.lea(rbp, __[rbp + 0x50]);
            a.mov(rax, __[rbp - 8]);
            a.pop(rbp);
            a.ret();
        });

        Assert.True(framed.HasFramePointer);
        Assert.False(other.HasFramePointer);

        // Of a part of the code, only another use of the register tells.
        Assert.True(Part(framed, 3).HasFramePointer);
        Assert.False(Part(other, 1).HasFramePointer);
        Assert.True(Part(other, 2).HasFramePointer);
        Assert.All(Enumerable.Range(0, 5), i => Assert.True(Part(handler, i).HasFramePointer));

        // What a handler gets is passed in another register outside of Windows.
        Assert.False(Part(handler, 0, windows: false).HasFramePointer);

        static NativeCode Part(NativeCode code, int from, bool windows = true) => new([.. code.Instructions.Skip(from)], windows, static _ => null, isWhole: false);
    }

    [Fact]
    public void Code_that_pushes_what_it_keeps_was_called()
    {
        NativeCode framed = Whole(static a =>
        {
            a.push(rbp);
            a.push(rbx);
            a.push(rax);
            a.lea(rbp, __[rsp + 0x10]);
            a.mov(rbx, rdi);
            a.mov(rax, __[rbp + 0x10]);
            a.ret();
        });
        NativeCode leaf = Whole(static a =>
        {
            Label other = a.CreateLabel();
            a.mov(eax, __dword_ptr[rdi + 8]);
            a.test(eax, eax);
            a.je(other);
            a.mov(rbx, __[rbp + 0x10]);
            a.Label(ref other);
            a.ret();
        });

        Assert.False(framed.TakesOver(1));
        Assert.False(leaf.TakesOver(1));
    }

    [Fact]
    public void A_part_of_the_code_that_ends_early_does_not_show_whether_it_took_over()
    {
        NativeCode code = Whole(static a =>
        {
            a.push(rax);
            a.push(rbx);
            a.mov(rbx, rdi);
            a.mov(rax, __[rsp + 0x18]);
            a.ret();
        });

        Assert.False(new NativeCode([code.Instructions[0], .. code.Instructions.Skip(2)], windows: false, static _ => null, isWhole: false, hasStart: true).TakesOver(0));
    }

    private static NativeCode Whole(Action<Assembler> write)
    {
        (byte[] code, List<ulong> starts) = Assembled(write);
        var decoder = Decoder.Create(64, new ByteArrayCodeReader(code), Start);
        return new NativeCode([.. starts.Select(_ => decoder.Decode())], windows: false, static _ => null);
    }

    private static IReadOnlyList<Instruction> Part(byte[] code, ulong stop, bool returns = false, ulong[]? starts = null, Func<Instruction, CallTarget?>? targets = null)
    {
        int first = Math.Max((int)(stop - Start) - Held, 0);
        int last = Math.Min((int)(stop - Start) + Held, code.Length);
        var memory = new RangeMemory(new() { [Start + (ulong)first] = code[first..last] });
        return [.. NativeCode.Part(memory, Start, Start + (ulong)code.Length, stop, returns, starts ?? [], targets ?? (static _ => null)).Where(i => i.NextIP <= Start + (ulong)last)];
    }

    private static (byte[] Code, List<ulong> Starts) Assembled(Action<Assembler>? write = null)
    {
        var assembler = new Assembler(64);
        (write ?? Method)(assembler);
        using var bytes = new MemoryStream();
        assembler.Assemble(new StreamCodeWriter(bytes), Start);
        byte[] code = bytes.ToArray();
        var decoder = Decoder.Create(64, new ByteArrayCodeReader(code), Start);
        List<ulong> starts = [];
        while (decoder.IP < Start + (ulong)code.Length)
        {
            starts.Add(decoder.Decode().IP);
        }

        return (code, starts);
    }

    // Instructions as the runtime's compiler writes them, of many lengths.
    private static void Method(Assembler a)
    {
        Label none = a.CreateLabel();
        Label next = a.CreateLabel();
        a.push(rbp);
        a.push(rbx);
        a.sub(rsp, 0x28);
        a.lea(rbp, __[rsp + 0x30]);
        a.mov(rbx, rdi);
        a.xor(r14d, r14d);
        a.mov(rax, __[rbx + 0x18]);
        a.Label(ref next);
        a.cmp(r14d, __[rax + 8]);
        a.jae(none);
        a.mov(ecx, r14d);
        a.mov(rdi, __[rax + (rcx * 8) + 0x10]);
        a.mov(rsi, 0x0000_7f5c_1234_5678UL);
        a.cmp(__qword_ptr[rdi], rsi);
        a.jne(none);
        a.mov(r15d, __dword_ptr[rdi + 0x120]);
        a.imul(r15d, r14d, 0xc8);
        a.vmovss(__dword_ptr[rbx + 0x20], xmm0);
        a.mov(__[rbp - 0x18], r15);
        a.call(Start + 0x4000);
        a.test(eax, eax);
        a.movzx(eax, __byte_ptr[rbx + 0x30]);
        a.add(__dword_ptr[rbx + 0x34], eax);
        a.inc(r14d);
        a.mov(rax, __[rbx + 0x18]);
        a.jmp(next);
        a.Label(ref none);
        a.add(rsp, 0x28);
        a.pop(rbx);
        a.pop(rbp);
        a.ret();
    }
}
