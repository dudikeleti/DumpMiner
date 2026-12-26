// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Native;
using DumpMiner.Tests.TestSupport;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Native;

/// <summary>
/// The call, or the jump in place of one, that sent a thread to an address where it could run nothing, proven by the
/// return address on top of its stack. The code is of one module, whose functions have unwind information.
/// </summary>
public sealed class NativeTransferTests
{
    private const uint Thread = 7;
    private const ulong Module = 0x7FFE_0000_0000;
    private const ulong Stack = 0x10_0000;
    private const ulong Object = 0x20_0000;
    private const ulong Bad = 0x4141_4000;

    private const int CallerAt = 0x1000;
    private const int CalleeAt = 0x1100;
    private const int ThunkAt = 0x1200;
    private const int SlotAt = 0x1300;
    private const int Rax = 0, Rbx = 3, Rdi = X64Registers.Rdi, R8 = 8, R12 = 12;

    // The bytes that end where the thread returns to, how far before that the call starts, and the slot it read.
    public static TheoryData<string, int, ulong?> Calls => new()
    {
        { "FF D0", 2, null }, // call rax
        { "41 FF D0", 3, null }, // call r8, whose last two bytes are call rax, which goes there as well
        { "FF 13", 2, Object }, // call [rbx]
        { "41 FF 94 C4 10 01 00 00", 8, Object + 0x118 }, // call [r12+rax*8+0x110]
        { "FF 15 F8 02 00 00", 6, Module + SlotAt }, // call [rip+0x2f8]
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public void The_call_is_the_instruction_that_the_return_address_follows(string code, int length, ulong? slot)
    {
        // With an index register, only the slot leads there; elsewhere rax holds the address as well.
        bool indexed = length == 8;
        NativeTransfer transfer = Assert.Single(Find(code, "C3", [(Rax, indexed ? 1 : Bad), (R8, Bad), (Rbx, Object), (R12, Object)]));

        Assert.Equal((Module + CallerAt + (ulong)(8 - length), length, slot), (transfer.Instruction.IP, transfer.Instruction.Length, transfer.Slot));
        Assert.Equal(Stack + 8, transfer.Registers.StackPointer);
    }

    [Theory]
    [InlineData("48 89 F8 FF E0", 3, null)] // mov rax, rdi; jmp rax
    [InlineData("85 C0 74 01 C3 FF 27", 5, Object)] // test eax, eax; je +1; ret; jmp [rdi]: past the first way out
    public void A_function_that_ends_with_a_jump_is_followed_from_the_call_to_it(string code, int offset, ulong? slot)
    {
        NativeTransfer transfer = Assert.Single(Find("E8 F8 00 00 00", code, [(Rax, Bad), (Rdi, Object)]));

        Assert.Equal((Module + CalleeAt + (ulong)offset, slot), (transfer.Instruction.IP, transfer.Slot));
        Assert.Equal(Stack, transfer.Registers.StackPointer);
    }

    [Fact]
    public void A_function_reached_through_another_that_ends_with_a_jump_to_it_is_followed_too() =>
        Assert.Equal(
            Module + CalleeAt + 3,
            Assert.Single(Find("E8 F8 01 00 00", "48 89 F8 FF E0", [(Rax, Bad)])).Instruction.IP); // call the thunk

    [Fact]
    public void Several_jumps_that_go_there_are_all_given() =>
        Assert.Equal(2, Find("E8 F8 00 00 00", "85 D2 74 02 FF E0 41 FF E0", [(Rax, Bad), (R8, Bad)]).Count); // test edx, edx; je +2; jmp rax; jmp r8

    [Theory]
    [InlineData("E8 F8 00 00 00", "C3")] // The function that was called returned to an address that was overwritten.
    [InlineData("E8 F8 00 00 00", "FF E1")] // It ends with a jump to elsewhere.
    [InlineData("FF D1", "C3")] // The call went elsewhere.
    [InlineData("90 90", "C3")] // No call.
    public void Nothing_is_given_where_no_call_or_jump_goes_there(string call, string callee) =>
        Assert.Empty(Find(call, callee, [(Rax, Bad), (1, Bad + 1)]));

    [Fact]
    public void The_registers_must_be_those_the_thread_stopped_with()
    {
        X64Registers registers = Registers([(Rax, Bad)]);
        registers.RipIsExact = false;
        RangeMemory memory = Memory("FF D0", "C3");
        using NativeModuleSet modules = Modules(memory);

        Assert.Empty(NativeTransfer.Find(registers, static target => target == Bad, memory, modules));
    }

    // A thread stops at address 0 when it calls a function through a null pointer. Its registers are all 0 here.
    [Theory]
    [InlineData("WINDOWS")]
    [InlineData("LINUX")]
    public void A_stack_goes_on_from_address_0_to_the_code_that_called_it(string platform)
    {
        var memory = new RangeMemory(Ranges("FF D0", "C3"), OSPlatform.Create(platform), (Thread, 0, Stack));
        using NativeModuleSet modules = Modules(memory);

        NativeEntry[] frames = [.. NativeStack.Read(modules, memory, runtime: null, Thread, [], cut: false, TestContext.Current.CancellationToken).Cast<NativeEntry>()];

        Assert.Equal([(0ul, Stack), (Module + CallerAt + 8, Stack + 8)], frames.Take(2).Select(static f => (f.InstructionPointer, f.StackPointer)));
        Assert.Equal((null, NativeFrameSource.LeafFunction), (frames[0].Note, frames[1].Source));
    }

    // A call just went there too, but the module describes the function: that is what finds the caller.
    [Fact]
    public void The_caller_of_a_function_stopped_at_its_first_instruction_comes_from_the_unwind_table()
    {
        string call = "E8" + Convert.ToHexString(BitConverter.GetBytes(CalleeAt - (CallerAt + 8)));
        var memory = new RangeMemory(Ranges(call, "C3"), OSPlatform.Windows, (Thread, Module + CalleeAt, Stack));
        using NativeModuleSet modules = Modules(memory);

        NativeEntry[] frames = [.. NativeStack.Read(modules, memory, runtime: null, Thread, [], cut: false, TestContext.Current.CancellationToken).Cast<NativeEntry>()];

        Assert.Equal((Module + CallerAt + 8, NativeFrameSource.UnwindTable), (frames[1].InstructionPointer, frames[1].Source));
    }

    // The frame that Windows pushes for an exception holds where the thread stopped, also when that is address 0.
    [Fact]
    public void Unwinding_goes_through_the_frame_of_an_exception_at_address_0()
    {
        Dictionary<ulong, byte[]> ranges = Ranges("FF D0", "C3");
        byte[] frame = new byte[40];
        BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(24), Stack + 0x100);
        ranges[Stack] = frame;
        var memory = new RangeMemory(ranges, OSPlatform.Windows);
        using NativeModuleSet modules = Modules(memory);
        var dispatcher = new X64Registers { Rip = Module + ThunkAt + 0x90, RipIsExact = false };
        dispatcher.Set(X64Registers.Rsp, Stack);

        UnwindStep step = modules.Find(Module)!.Unwind!.Unwind(dispatcher, new StackMemory(memory));

        Assert.Equal((false, NativeFrameSource.InterruptedContext), (step.EndOfStack, step.Source));
        X64Registers stopped = Assert.IsType<X64Registers>(step.Caller);
        Assert.Equal((0ul, Stack + 0x100, true), (stopped.Rip, stopped.StackPointer, stopped.RipIsExact));
    }

    private static List<NativeTransfer> Find(string call, string callee, (int Register, ulong Value)[] registers)
    {
        RangeMemory memory = Memory(call, callee);
        using NativeModuleSet modules = Modules(memory);
        return NativeTransfer.Find(Registers(registers), static target => target == Bad, memory, modules);
    }

    private static X64Registers Registers((int Register, ulong Value)[] values)
    {
        var registers = new X64Registers { Rip = Bad, RipIsExact = true };
        registers.Set(X64Registers.Rsp, Stack);
        foreach ((int register, ulong value) in values)
        {
            registers.Set(register, value);
        }

        return registers;
    }

    private static RangeMemory Memory(string call, string callee) => new(Ranges(call, callee), OSPlatform.Windows);

    private static NativeModuleSet Modules(RangeMemory memory) =>
        new([Assert.IsType<ModuleInfo>(ModuleInfo.TryCreate(memory, Module, "module.dll", new DataTargetLimits()), exactMatch: false)], memory, _ => null);

    // The call ends 8 bytes into its function, and the return address after it is on top of the stack.
    private static Dictionary<ulong, byte[]> Ranges(string call, string callee)
    {
        byte[] called = new byte[0x200];
        BitConverter.GetBytes(Bad).CopyTo(called, 0);
        BitConverter.GetBytes(Bad).CopyTo(called, 0x118);
        byte[] image = Image();
        byte[] instruction = Convert.FromHexString(call.Replace(" ", string.Empty, StringComparison.Ordinal));
        image.AsSpan(CallerAt, 0x40).Fill(0x90);
        instruction.CopyTo(image, CallerAt + 8 - instruction.Length);
        Convert.FromHexString(callee.Replace(" ", string.Empty, StringComparison.Ordinal)).CopyTo(image, CalleeAt);
        ((byte[])[0xE9, 0xFB, 0xFE, 0xFF, 0xFF]).CopyTo(image, ThunkAt); // jmp to the callee
        BitConverter.GetBytes(Bad).CopyTo(image, SlotAt);
        return new() { [Module] = image, [Stack] = BitConverter.GetBytes(Module + CallerAt + 8), [Object] = called };
    }

    // A PE32+ image without sections, with a table of its functions: the caller, the callee, the thunk, and one that an
    // exception's frame lies on top of.
    private static byte[] Image()
    {
        const int Table = 0x600, Plain = 0x700, Exception = 0x710;
        byte[] image = new byte[0x2000];
        "MZ"u8.CopyTo(image);
        Write(0x3C, 0x80);
        "PE\0\0"u8.CopyTo(image.AsSpan(0x80));
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x84), 0x8664);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x94), 240);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x96), 0x2022);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x98), 0x20B);
        Write(0x98 + 56, (uint)image.Length);
        Write(0x98 + 60, 0x400);
        Write(0x98 + 108, 16);
        Write(0x98 + 112 + (3 * 8), Table);

        (uint Begin, uint End, uint Unwind)[] functions =
        [
            (CallerAt, CallerAt + 0x40, Plain),
            (CalleeAt, CalleeAt + 0x40, Plain),
            (ThunkAt, ThunkAt + 5, Plain),
            (ThunkAt + 0x80, ThunkAt + 0xA0, Exception),
        ];
        Write(0x98 + 112 + (3 * 8) + 4, (uint)functions.Length * 12);
        for (int i = 0; i < functions.Length; i++)
        {
            Write(Table + (i * 12), functions[i].Begin);
            Write(Table + (i * 12) + 4, functions[i].End);
            Write(Table + (i * 12) + 8, functions[i].Unwind);
        }

        // UNWIND_INFO: version 1, no prolog, no codes; and one code, UWOP_PUSH_MACHFRAME.
        ((byte[])[1, 0, 0, 0]).CopyTo(image, Plain);
        ((byte[])[1, 0, 1, 0, 0, 0x0A]).CopyTo(image, Exception);
        return image;

        void Write(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at), value);
    }
}
