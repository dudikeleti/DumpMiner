// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Iced.Intel;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Native;

/// <summary>
/// The instruction that sent a thread to the address it stopped at, where it ran nothing: a call, or the jump that
/// compilers write in place of a call that is the last thing a function does.
/// </summary>
/// <param name="Instruction">The instruction.</param>
/// <param name="Slot">Where it read the address to run from; null when a register held it, or the instruction names it.</param>
/// <param name="Registers">The registers it ran with.</param>
internal sealed record NativeTransfer(Instruction Instruction, ulong? Slot, X64Registers Registers)
{
    // The shortest call goes through a register; the longest reads its target at a base, an index and a 32-bit
    // displacement, with a REX and a notrack prefix.
    private const int MinCallBytes = 2;
    private const int MaxCallBytes = 9;

    private const int MaxFunctionBytes = 0x4000;
    private const int MaxFunctions = 16;

    /// <summary>
    /// What sent the thread to where it stopped, as the return address on top of its stack proves. Empty when nothing
    /// there does, as after a return to an address that was overwritten. More than one when a function has several jumps
    /// that go there, which are the same for the caller but not for what went wrong.
    /// </summary>
    /// <param name="stopped">The registers the thread stopped with.</param>
    /// <param name="reaches">Whether the thread stopped at the first instruction of the code at an address, or in it before it kept anything on the stack.</param>
    /// <param name="memory">The dump's memory.</param>
    /// <param name="modules">The dump's modules.</param>
    public static List<NativeTransfer> Find(X64Registers stopped, Func<ulong, bool> reaches, IDataReader memory, NativeModuleSet modules)
    {
        if (!stopped.RipIsExact || !new StackMemory(memory).TryReadPointer(stopped.StackPointer, out ulong returnAddress))
        {
            return [];
        }

        X64Registers calling = stopped.Clone();
        calling.Set(X64Registers.Rsp, stopped.StackPointer + sizeof(ulong));
        List<Instruction> calls = CallsBefore(returnAddress, memory, modules);
        foreach (Instruction call in calls)
        {
            if (Target(call, calling, memory, modules) is ({ } target, var slot) && reaches(target))
            {
                return [new(call, slot, calling)];
            }
        }

        // The registers of a call to a function that ran are not known any more, but the code names most functions.
        return Target(calls.FirstOrDefault(), new X64Registers(), memory, modules).Address is { } function ? Jumps(function, stopped, reaches, memory, modules) : [];
    }

    /// <summary>
    /// The call instructions that end at the return address, the longest first: without its first byte, a call can be
    /// another call, such as <c>call r8</c> and <c>call rax</c>.
    /// </summary>
    private static List<Instruction> CallsBefore(ulong returnAddress, IDataReader memory, NativeModuleSet modules)
    {
        List<Instruction> calls = [];
        byte[] code = new byte[MaxCallBytes];
        if (returnAddress < MaxCallBytes || !TryRead(returnAddress - MaxCallBytes, code, memory, modules))
        {
            return calls;
        }

        for (int length = MaxCallBytes; length >= MinCallBytes; length--)
        {
            var decoder = Decoder.Create(64, new ByteArrayCodeReader(code, MaxCallBytes - length, length), returnAddress - (ulong)length);
            decoder.Decode(out Instruction instruction);
            if (!instruction.IsInvalid && instruction.Length == length && instruction.FlowControl is FlowControl.Call or FlowControl.IndirectCall)
            {
                calls.Add(instruction);
            }
        }

        return calls;
    }

    // The jumps of a function that go to where the thread stopped, and of the functions that it ends in with a jump, such
    // as an entry of a linkage table, or its own part for unlikely cases.
    private static List<NativeTransfer> Jumps(ulong function, X64Registers stopped, Func<ulong, bool> reaches, IDataReader memory, NativeModuleSet modules)
    {
        List<NativeTransfer> jumps = [];
        List<ulong> functions = [function];
        var nothing = new X64Registers();
        for (int i = 0; i < functions.Count; i++)
        {
            UnwindTable? table = modules.Find(functions[i])?.Unwind;
            // Without an entry of its own, a function ends for sure only where its first path does.
            bool recorded = table?.FunctionStart(functions[i]) == functions[i];
            foreach (Instruction instruction in Code(functions[i], memory, modules))
            {
                if (instruction.IsInvalid || recorded && table!.FunctionStart(instruction.IP) != functions[i])
                {
                    break;
                }

                if (instruction.FlowControl is FlowControl.UnconditionalBranch or FlowControl.IndirectBranch or FlowControl.ConditionalBranch)
                {
                    if (Target(instruction, stopped, memory, modules) is ({ } target, var slot) && reaches(target))
                    {
                        jumps.Add(new(instruction, slot, stopped));
                    }
                    else if (Target(instruction, nothing, memory, modules).Address is { } next && functions.Count < MaxFunctions && !functions.Contains(next)
                        && (recorded ? table!.FunctionStart(next) != functions[i] : instruction.FlowControl != FlowControl.ConditionalBranch))
                    {
                        functions.Add(next);
                    }
                }

                if (!recorded && instruction.FlowControl is FlowControl.UnconditionalBranch or FlowControl.IndirectBranch or FlowControl.Return)
                {
                    break;
                }
            }
        }

        return jumps;
    }

    private static Decoder Code(ulong address, IDataReader memory, NativeModuleSet modules)
    {
        // What follows the function can be missing: the most that is there is read.
        byte[] code = new byte[MaxFunctionBytes];
        while (code.Length > 0 && !TryRead(address, code, memory, modules))
        {
            code = new byte[code.Length / 2];
        }

        return Decoder.Create(64, new ByteArrayCodeReader(code), address);
    }

    private static bool TryRead(ulong address, byte[] code, IDataReader memory, NativeModuleSet modules) =>
        memory.Read(address, code) == code.Length || modules.Find(address)?.TryRead(address, code) == true;

    // Where a call or a jump goes, and the slot it reads that from; null for what the registers do not tell.
    private static (ulong? Address, ulong? Slot) Target(in Instruction instruction, X64Registers registers, IDataReader memory, NativeModuleSet modules)
    {
        switch (instruction.Op0Kind)
        {
            case OpKind.NearBranch64:
                return (instruction.NearBranch64, null);
            case OpKind.Register:
                return (registers.ValueOf(instruction.Op0Register), null);
            case OpKind.Memory when instruction.TryGetVirtualAddress(0, 0, out ulong slot, (Register register, int _, int _, out ulong value) =>
            {
                // The base of every segment but fs and gs is 0 in 64-bit code.
                ulong? known = register is Register.ES or Register.CS or Register.SS or Register.DS ? 0 : registers.ValueOf(register);
                value = known ?? 0;
                return known is not null;
            }):
                return (new StackMemory(memory).TryReadPointer(slot, out ulong address) ? address
                    : modules.Find(slot) is { } module ? ExportTable.FindLinkedElfFunction(module, slot)
                    : null, slot);
            default:
                return default;
        }
    }
}
